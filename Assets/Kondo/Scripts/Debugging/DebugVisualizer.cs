using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using Kondo.Core;
using Kondo.Pointing;
using NuitrackSDK;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Kondo.Debugging
{
    /// <summary>
    /// Scene-view gizmos (sensor pose, screen rect, skeletons, aim rays) and an F1-toggled
    /// runtime stats overlay. A calibration fallback warning is shown even when the
    /// overlay is hidden.
    ///
    /// Also runs the Nuitrack startup/acquisition diagnostics: every stage from "Nuitrack
    /// initialized" through "first depth frame" to "skeleton acquired" is logged once to the
    /// console (grep for [KondoStartup]) with a seconds-since-app-start timestamp, and the
    /// same lines are mirrored into the F1 overlay. The READY line is the signal that the
    /// SDK is streaming and a person can step in front of the sensor to be tracked.
    /// </summary>
    public class DebugVisualizer : MonoBehaviour
    {
        [Header("References")]
        public SensorPoseCalibrator calibrator;
        public ProjectionScreen screen;
        public UserPointerManager pointerManager;
        public Text statsText;

        [Header("Settings")]
        [Tooltip("Project-wide interaction behavior; the gizmo/overlay toggles live in its Debug Visualizer block.")]
        public Kondo.Core.InteractionSettings settings;

        public bool drawSensorPose => settings == null || settings.drawSensorPose;
        public bool drawScreenRect => settings == null || settings.drawScreenRect;
        public bool drawFloorGrid => settings == null || settings.drawFloorGrid;
        public bool drawSkeletons => settings == null || settings.drawSkeletons;
        public bool drawRays => settings == null || settings.drawRays;
        public bool statsHotkeyEnabled => settings == null || settings.statsHotkeyEnabled;

        /// <summary>Runtime overlay visibility, seeded from the settings asset and toggled by F1 — a hotkey press must never dirty the shared asset.</summary>
        [System.NonSerialized] bool statsOverlayVisible = true;

        readonly StringBuilder sb = new StringBuilder(1024);
        float fpsSmoothed;

        // ---- Nuitrack startup / acquisition diagnostics ----
        // One-shot stage flags + change detection; console log lines are prefixed
        // [KondoStartup] and mirrored into the F1 overlay (last StartupLogMaxLines shown).
        const int StartupLogMaxLines = 14;
        const float NoSkeletonNagSeconds = 5f;
        const float WaitingHeartbeatSeconds = 10f;
        const float DepthStallSeconds = 3f;

        readonly List<string> startupLog = new List<string>();
        NuitrackManager nuitrackManager;
        bool loggedBoot, loggedInit, loggedDepth, loggedColor, loggedUserFrame, loggedSkeletonizer;
        bool loggedFloor, loggedReady, loggedFirstSkeleton, loggedFirstUv, warnedDepthStall;
        ulong lastDepthTimestamp, lastUserFrameTimestamp;
        int depthFrameCount;
        float lastDepthFrameTime;
        SensorPoseCalibrator.PoseSource loggedPoseSource = SensorPoseCalibrator.PoseSource.None;
        readonly HashSet<int> segmentedIds = new HashSet<int>();
        readonly HashSet<int> skeletonIds = new HashSet<int>();
        readonly HashSet<int> bodyIds = new HashSet<int>();
        readonly Dictionary<int, float> segmentedSince = new Dictionary<int, float>();
        readonly Dictionary<int, float> nextNoSkeletonNag = new Dictionary<int, float>();
        readonly List<int> idScratch = new List<int>();
        readonly List<int> removeScratch = new List<int>();
        int loggedActiveUser = -1;
        float nextWaitingHeartbeat;

        void Awake()
        {
            statsOverlayVisible = settings == null || settings.showStatsOverlay;
        }

        void Update()
        {
            UpdateStartupDiagnostics();
#if ENABLE_INPUT_SYSTEM
            if (statsHotkeyEnabled && Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame)
                statsOverlayVisible = !statsOverlayVisible;
#endif
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f)
                fpsSmoothed = Mathf.Lerp(fpsSmoothed, 1f / dt, 0.05f);

            if (statsText == null)
                return;

            bool warning = calibrator != null && calibrator.Source == SensorPoseCalibrator.PoseSource.ManualFallback;
            statsText.enabled = statsOverlayVisible || warning;
            if (statsText.enabled)
                statsText.text = BuildStats(warningOnly: warning && !statsOverlayVisible);
        }

        string BuildStats(bool warningOnly)
        {
            sb.Clear();

            if (calibrator != null)
                sb.AppendLine(calibrator.StatusText);
            if (warningOnly)
                return sb.ToString();

            sb.AppendLine($"render {fpsSmoothed:F0} fps");

            if (pointerManager != null)
            {
                sb.AppendLine($"active user: {(pointerManager.ActiveUserId >= 0 ? pointerManager.ActiveUserId.ToString() : "none")}");
                foreach (var kv in pointerManager.States)
                {
                    UserPointerManager.PointerState st = kv.Value;
                    AimSample s = st.Sample;
                    string marker = kv.Key == pointerManager.ActiveUserId ? "►" : " ";
                    sb.Append($"{marker} user {kv.Key}: ");
                    sb.Append(s.IsPointing ? "POINTING" : "idle    ");
                    sb.Append($"  arm={s.Arm}");
                    sb.Append(s.HasRay ? $"  model={s.ModelUsed}  q={s.Quality:F2}" : "  no ray");
                    if (!float.IsInfinity(st.Centrality))
                        sb.Append($"  center|x|={st.Centrality:F2}m");
                    float age = st.Solver is PointingArmSolver armSolver ? armSolver.FreshDataAge : float.PositiveInfinity;
                    sb.Append(float.IsInfinity(age) ? "  data: none" : $"  data age={age * 1000f:F0}ms");
                    if (s.HasScreenUV)
                        sb.Append($"  uv=({st.Uv.x:F2},{st.Uv.y:F2}){(s.OnScreen ? "" : " OFF")}");
                    sb.AppendLine();
                }
            }

            if (startupLog.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"— nuitrack startup log ({startupLog.Count} events) —");
                int first = Mathf.Max(0, startupLog.Count - StartupLogMaxLines);
                if (first > 0)
                    sb.AppendLine($"  … {first} earlier (see console / Player.log)");
                for (int i = first; i < startupLog.Count; i++)
                    sb.AppendLine(startupLog[i]);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Polls the Nuitrack SDK and the Kondo pipeline for startup/acquisition milestones and
        /// logs each exactly once (per occurrence), timestamped with seconds since app start.
        /// Runs every frame regardless of overlay visibility so the console log is complete.
        /// </summary>
        void UpdateStartupDiagnostics()
        {
            float now = Time.realtimeSinceStartup;

            if (!loggedBoot)
            {
                loggedBoot = true;
                nuitrackManager = FindFirstObjectByType<NuitrackManager>();
                LogStage(nuitrackManager != null
                    ? "scene up — NuitrackManager present, waiting for Nuitrack init"
                    : "scene up — NO NuitrackManager in scene, sensor pipeline unavailable", warning: nuitrackManager == null);
            }

            if (!loggedInit && nuitrackManager != null && nuitrackManager.NuitrackInitialized)
            {
                loggedInit = true;
                LogStage($"nuitrack INITIALIZED (Init + Run OK){DescribeDevices()}");
            }

            // Calibration outcome — independent of Nuitrack init (the timeout fallback fires
            // even when the sensor never delivers a floor plane).
            if (calibrator != null && calibrator.Source != loggedPoseSource)
            {
                loggedPoseSource = calibrator.Source;
                switch (loggedPoseSource)
                {
                    case SensorPoseCalibrator.PoseSource.FloorPlane:
                        LogStage($"CALIBRATED from floor plane — h={calibrator.CurrentHeight:F2}m tilt={calibrator.CurrentTiltDegrees:F1}° ({calibrator.SampleCount} samples)");
                        break;
                    case SensorPoseCalibrator.PoseSource.ManualFallback:
                        LogStage($"calibration TIMED OUT waiting for floor plane — manual fallback pose h={calibrator.CurrentHeight:F2}m tilt={calibrator.CurrentTiltDegrees:F1}°", warning: true);
                        break;
                    case SensorPoseCalibrator.PoseSource.ManualOverride:
                        LogStage($"calibration: manual override pose h={calibrator.CurrentHeight:F2}m tilt={calibrator.CurrentTiltDegrees:F1}°");
                        break;
                    case SensorPoseCalibrator.PoseSource.Recording:
                        LogStage("calibration: pose replayed from recording");
                        break;
                }
            }

            // Kondo pipeline milestones — also meaningful during recording playback.
            if (pointerManager != null)
            {
                if (!loggedFirstUv)
                {
                    foreach (var kv in pointerManager.States)
                    {
                        if (kv.Value.Sample.HasScreenUV)
                        {
                            loggedFirstUv = true;
                            LogStage($"first SCREEN UV — user {kv.Key}'s aim is on the screen, cursor can move");
                            break;
                        }
                    }
                }
                if (pointerManager.ActiveUserId != loggedActiveUser)
                {
                    loggedActiveUser = pointerManager.ActiveUserId;
                    LogStage(loggedActiveUser >= 0 ? $"active user → {loggedActiveUser}" : "active user → none");
                }

                // "Body usable" is stricter than "skeleton acquired": the torso/waist/shoulder
                // joints must pass the confidence + good-depth gates. It is the exact signal the
                // screensaver's wake presence check reads, so log its per-user rise and fall.
                foreach (var kv in pointerManager.States)
                {
                    if (kv.Value.HasBody && bodyIds.Add(kv.Key))
                    {
                        Vector3 p = kv.Value.BodyPosition;
                        string zone = p.z <= pointerManager.maxSelectZ ? "SELECT zone"
                                    : p.z <= pointerManager.maxHoverZ ? "HOVER zone"
                                    : $"outside zones (hover ends at z={pointerManager.maxHoverZ:F2}m)";
                        LogStage($"body usable — user {kv.Key} at z={p.z:F2}m, {zone} — can wake/interact");
                    }
                    else if (!kv.Value.HasBody && bodyIds.Remove(kv.Key))
                    {
                        LogStage($"body no longer usable — user {kv.Key} (joints below confidence/depth gate or stale)");
                    }
                }
                removeScratch.Clear();
                foreach (int id in bodyIds)
                    if (!pointerManager.States.ContainsKey(id))
                        removeScratch.Add(id);
                foreach (int id in removeScratch)
                {
                    bodyIds.Remove(id);
                    LogStage($"body no longer usable — user {id} (user dropped)");
                }
            }

            // Everything below reads live sensor data; nothing arrives before init completes.
            if (nuitrackManager == null || !nuitrackManager.NuitrackInitialized)
                return;
            if (NuitrackManager.sensorsData == null || NuitrackManager.sensorsData.Count == 0)
                return;
            SensorData sd = NuitrackManager.sensorsData[0];

            if (sd.DepthFrame != null)
            {
                if (!loggedDepth)
                {
                    loggedDepth = true;
                    LogStage($"first DEPTH frame ({sd.DepthFrame.Cols}x{sd.DepthFrame.Rows}) — sensor is streaming");
                }
                if (sd.DepthFrame.Timestamp != lastDepthTimestamp)
                {
                    lastDepthTimestamp = sd.DepthFrame.Timestamp;
                    depthFrameCount++;
                    lastDepthFrameTime = now;
                    if (warnedDepthStall)
                    {
                        warnedDepthStall = false;
                        LogStage("depth stream resumed");
                    }
                }
                else if (!warnedDepthStall && now - lastDepthFrameTime > DepthStallSeconds)
                {
                    warnedDepthStall = true;
                    LogStage($"depth stream STALLED — no new frame for {now - lastDepthFrameTime:F1}s", warning: true);
                }
            }

            if (!loggedColor && sd.ColorFrame != null)
            {
                loggedColor = true;
                LogStage($"first COLOR frame ({sd.ColorFrame.Cols}x{sd.ColorFrame.Rows})");
            }

            if (!loggedUserFrame && sd.UserFrame != null)
            {
                loggedUserFrame = true;
                LogStage("first USER-SEGMENTATION frame — person detection is running");
            }

            // The skeletonizer emits frames even with nobody in view; a moving timestamp is
            // proof the module is alive before the first person ever appears.
            if (!loggedSkeletonizer && sd.SkeletonTracker != null)
            {
                try
                {
                    var skeletonData = sd.SkeletonTracker.GetSkeletonData();
                    if (skeletonData != null && skeletonData.Timestamp != 0)
                    {
                        loggedSkeletonizer = true;
                        LogStage($"first SKELETON-TRACKER frame ({skeletonData.NumUsers} users) — skeletonizer is running");
                    }
                }
                catch { /* diagnostics must never take down the kiosk */ }
            }

            if (!loggedFloor && sd.Floor != null)
            {
                loggedFloor = true;
                LogStage($"first FLOOR PLANE from sensor (height≈{Mathf.Abs(sd.Floor.Value.GetDistanceToPoint(Vector3.zero)):F2}m)");
            }

            if (!loggedReady && loggedDepth && loggedUserFrame && calibrator != null && calibrator.IsCalibrated)
            {
                loggedReady = true;
                LogStage("READY — sensor streaming, trackers running, pose calibrated. Step in front of the sensor to be tracked.");
                nextWaitingHeartbeat = now + WaitingHeartbeatSeconds;
            }

            UpdateUserAcquisitionDiagnostics(sd, now);

            if (loggedReady && !loggedFirstSkeleton && now >= nextWaitingHeartbeat)
            {
                nextWaitingHeartbeat = now + WaitingHeartbeatSeconds;
                LogStage($"waiting for first skeleton… depth frames: {depthFrameCount}, segmented users: {segmentedIds.Count}");
            }
        }

        /// <summary>
        /// Tracks per-user appear/disappear through Nuitrack's two person stages: segmentation
        /// (UserFrame — "a person-shaped blob exists") and skeletonization (Users — "joints are
        /// tracked"). The gap between the two is the acquisition delay being diagnosed.
        /// </summary>
        void UpdateUserAcquisitionDiagnostics(SensorData sd, float now)
        {
            if (sd.UserFrame != null && sd.UserFrame.Timestamp != lastUserFrameTimestamp)
            {
                lastUserFrameTimestamp = sd.UserFrame.Timestamp;
                nuitrack.User[] users = sd.UserFrame.Users;

                idScratch.Clear();
                if (users != null)
                    foreach (nuitrack.User user in users)
                        idScratch.Add(user.ID);

                foreach (int id in idScratch)
                    if (segmentedIds.Add(id))
                    {
                        segmentedSince[id] = now;
                        nextNoSkeletonNag[id] = now + NoSkeletonNagSeconds;
                        LogStage($"segmentation DETECTED person — user {id} ({idScratch.Count} in view)");
                    }

                removeScratch.Clear();
                foreach (int id in segmentedIds)
                    if (!idScratch.Contains(id))
                        removeScratch.Add(id);
                foreach (int id in removeScratch)
                {
                    segmentedIds.Remove(id);
                    segmentedSince.Remove(id);
                    nextNoSkeletonNag.Remove(id);
                    LogStage($"segmentation lost user {id}");
                }
            }

            // Membership matches what UserPointerManager consumes: users with a skeleton.
            idScratch.Clear();
            foreach (UserData user in sd.Users)
                if (user != null && user.Skeleton != null)
                    idScratch.Add(user.ID);

            foreach (int id in idScratch)
                if (skeletonIds.Add(id))
                {
                    string wait = segmentedSince.TryGetValue(id, out float since) ? $" ({now - since:F1}s after segmentation)" : "";
                    if (!loggedFirstSkeleton)
                    {
                        loggedFirstSkeleton = true;
                        LogStage($"SKELETON ACQUIRED — user {id}{wait} — TRACKING");
                    }
                    else
                    {
                        LogStage($"skeleton acquired — user {id}{wait}");
                    }
                    nextNoSkeletonNag.Remove(id);
                }

            removeScratch.Clear();
            foreach (int id in skeletonIds)
                if (!idScratch.Contains(id))
                    removeScratch.Add(id);
            foreach (int id in removeScratch)
            {
                skeletonIds.Remove(id);
                LogStage($"skeleton lost — user {id}");
            }

            // The key bisection for slow acquisition: Nuitrack sees a person-shaped blob but
            // the skeletonizer still hasn't produced joints for them.
            foreach (int id in segmentedIds)
                if (!skeletonIds.Contains(id) && nextNoSkeletonNag.TryGetValue(id, out float nagAt) && now >= nagAt)
                {
                    nextNoSkeletonNag[id] = now + NoSkeletonNagSeconds;
                    LogStage($"user {id} segmented for {now - segmentedSince[id]:F1}s but still NO SKELETON", warning: true);
                }
        }

        void LogStage(string message, bool warning = false)
        {
            float t = Time.realtimeSinceStartup;
            startupLog.Add($"[{t,7:F2}s] {(warning ? "!! " : "")}{message}");
            string line = $"[KondoStartup] t={t:F2}s — {message}";
            if (warning)
                Debug.LogWarning(line);
            else
                Debug.Log(line);
        }

        string DescribeDevices()
        {
            try
            {
                var devices = nuitrackManager.devices;
                if (devices == null || devices.Count == 0)
                    return " — no devices listed";
                string name = devices[0].GetInfo(nuitrack.device.DeviceInfoType.DEVICE_NAME);
                string serial = devices[0].GetInfo(nuitrack.device.DeviceInfoType.SERIAL_NUMBER);
                return $" — device: {name} s/n {serial}{(devices.Count > 1 ? $" (+{devices.Count - 1} more)" : "")}";
            }
            catch
            {
                return ""; // native GetInfo failure is not worth breaking the log line over
            }
        }

        void OnDrawGizmos()
        {
            if (calibrator == null || screen == null)
                return;

            Matrix4x4 roomFromSensor = Application.isPlaying && calibrator.IsCalibrated
                ? calibrator.RoomFromSensor
                : Matrix4x4.TRS(
                    new Vector3(0f, calibrator.mountHeightMeters, 0f),
                    Quaternion.Euler(calibrator.tiltDownDegrees, 0f, calibrator.rollDegrees),
                    Vector3.one);

            Vector3 sensorPos = roomFromSensor.MultiplyPoint3x4(Vector3.zero);

            if (drawSensorPose)
            {
                Gizmos.color = Color.red;
                Gizmos.DrawRay(sensorPos, roomFromSensor.MultiplyVector(Vector3.right) * 0.4f);
                Gizmos.color = Color.green;
                Gizmos.DrawRay(sensorPos, roomFromSensor.MultiplyVector(Vector3.up) * 0.4f);
                Gizmos.color = Color.blue;
                Gizmos.DrawRay(sensorPos, roomFromSensor.MultiplyVector(Vector3.forward) * 1.2f);
                Gizmos.color = Color.white;
                Gizmos.DrawWireSphere(sensorPos, 0.06f);
            }

            if (drawScreenRect)
            {
                Vector3 c = screen.ScreenCenter;
                Vector3 right = Vector3.right * screen.screenWidthMeters * 0.5f;
                Vector3 up = Vector3.up * screen.screenHeightMeters * 0.5f;
                Gizmos.color = Color.cyan;
                Gizmos.DrawLine(c - right - up, c + right - up);
                Gizmos.DrawLine(c + right - up, c + right + up);
                Gizmos.DrawLine(c + right + up, c - right + up);
                Gizmos.DrawLine(c - right + up, c - right - up);
                Gizmos.color = new Color(0f, 1f, 1f, 0.4f);
                Gizmos.DrawLine(c - right * 0.1f, c + right * 0.1f);
                Gizmos.DrawLine(c - up * 0.1f, c + up * 0.1f);
            }

            if (drawFloorGrid)
            {
                Gizmos.color = new Color(0.5f, 0.5f, 0.5f, 0.5f);
                for (int i = -3; i <= 3; i++)
                {
                    Gizmos.DrawLine(new Vector3(i, 0f, 0f), new Vector3(i, 0f, 6f));
                    Gizmos.DrawLine(new Vector3(-3f, 0f, i + 3f), new Vector3(3f, 0f, i + 3f));
                }
            }

            if (!Application.isPlaying || pointerManager == null)
                return;

            foreach (var kv in pointerManager.States)
            {
                UserPointerManager.PointerState st = kv.Value;
                bool isActive = kv.Key == pointerManager.ActiveUserId;

                if (drawSkeletons && st.Solver is PointingArmSolver armSolver)
                {
                    foreach (JointTracker tracker in armSolver.Trackers.Values)
                    {
                        if (!tracker.IsUsable)
                            continue;
                        Gizmos.color = Color.Lerp(Color.red, Color.green, tracker.Quality);
                        Gizmos.DrawSphere(tracker.Position, 0.035f);
                    }
                }

                if (drawRays && st.Sample.HasRay)
                {
                    Gizmos.color = isActive ? Color.yellow : new Color(0.6f, 0.6f, 0.6f, 0.8f);
                    Vector3 end = st.Sample.HasScreenUV
                        ? st.Sample.RoomHit
                        : st.Sample.RoomRay.origin + st.Sample.RoomRay.direction * 5f;
                    Gizmos.DrawLine(st.Sample.RoomRay.origin, end);
                    if (st.Sample.HasScreenUV)
                        Gizmos.DrawWireSphere(st.Sample.RoomHit, 0.05f);
                }
            }
        }
    }
}
