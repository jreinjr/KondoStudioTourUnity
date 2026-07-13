using System.Collections.Generic;
using UnityEngine;
using Kondo.Core;
using Kondo.UI;
using NuitrackSDK;

namespace Kondo.Pointing
{
    /// <summary>
    /// Orchestrates the pointing system: enumerates Nuitrack users, runs one
    /// <see cref="PointingArmSolver"/> per user, applies the screen-space cursor filter,
    /// selects the active user (centermost pointing skeleton, with sticky switching),
    /// and drives the cursor views.
    /// </summary>
    public class UserPointerManager : MonoBehaviour
    {
        [Header("References")]
        public SensorPoseCalibrator calibrator;
        public ProjectionScreen screen;
        public RectTransform cursorCanvas;
        [Tooltip("Classic ring/dot cursor prefab (used when Cursor Mode = Classic).")]
        public PointerCursorView cursorPrefab;
        [Tooltip("Animated cursor prefab with an Animator Controller (used when Cursor Mode = Animated). If unassigned, falls back to the classic prefab.")]
        public PointerCursorView animatedCursorPrefab;

        [Tooltip("Replays a recorded session when Input Source = NuitrackRecording.")]
        public Kondo.Recording.NuitrackRecordingPlayer recordingPlayer;

        [Header("Settings")]
        [Tooltip("Project-wide interaction behavior (modes, solver tuning, zones, cursor lifecycle). All tunables live on this shared asset; only scene references stay on the component.")]
        public InteractionSettings settings;

        [Tooltip("Per-install venue measurements (room-X ↔ screen-X mapping for the horizontal modes and floor buttons).")]
        public VenueSettings venue;

        public PointerCursorMode cursorMode => settings != null ? settings.cursorMode : PointerCursorMode.Classic;
        public PointingMode pointingMode => settings != null ? settings.pointingMode : PointingMode.ArmRay;
        public NuitrackInputSource inputSource => settings != null ? settings.inputSource : NuitrackInputSource.LiveSensor;

        static readonly HorizontalPointingConfig FallbackHorizontalPointing = new HorizontalPointingConfig();
        public HorizontalPointingConfig horizontalPointing => settings != null ? settings.horizontalPointing : FallbackHorizontalPointing;

        /// <summary>Room-space X (meters) that maps to the left screen edge (U=0) before flip. Venue calibration, shared with the floor buttons.</summary>
        public float RoomXAtLeftEdgeMeters => venue != null ? venue.roomXAtLeftEdgeMeters : -1.5f;

        /// <summary>Room-space X (meters) that maps to the right screen edge (U=1) before flip.</summary>
        public float RoomXAtRightEdgeMeters => venue != null ? venue.roomXAtRightEdgeMeters : 1.5f;

        /// <summary>
        /// True for the horizontal-only modes where the cursor's lateral position is the whole
        /// aim signal — the vertical either encodes the user's depth (rising as they approach)
        /// or glides along the slide's hotspot points (SpineHotspotLerp) — so it never reliably
        /// coincides with a hotspot. Hotspot hover matches on horizontal position alone in
        /// these modes.
        /// </summary>
        public bool IsHorizontalPointing =>
            pointingMode == PointingMode.SpineHorizontal || pointingMode == PointingMode.JointBoundsCenter
            || pointingMode == PointingMode.MouseOverrideWithDistance
            || pointingMode == PointingMode.SpineHotspotLerp;

        /// <summary>
        /// True for the development mouse-override modes, where the synthetic mouse cursor IS the
        /// pointer and must stay visible even when the slideshow hides skeleton cursors (the
        /// floor-button interaction model).
        /// </summary>
        public bool IsMouseDriven =>
            pointingMode == PointingMode.MouseOverride || pointingMode == PointingMode.MouseOverrideWithDistance;

        static readonly BoxCursorConfig FallbackBoxCursor = new BoxCursorConfig();
        public BoxCursorConfig boxCursor => settings != null ? settings.boxCursor : FallbackBoxCursor;

        static readonly HotspotLerpConfig FallbackHotspotLerp = new HotspotLerpConfig();
        public HotspotLerpConfig hotspotLerp => settings != null ? settings.hotspotLerp : FallbackHotspotLerp;

        static readonly JointFilterConfig FallbackJointFilter = new JointFilterConfig();
        public JointFilterConfig jointFilter => settings != null ? settings.jointFilter : FallbackJointFilter;

        static readonly RayModelConfig FallbackRayModel = new RayModelConfig();
        public RayModelConfig rayModel => settings != null ? settings.rayModel : FallbackRayModel;

        static readonly PointingDetectionConfig FallbackPointingDetection = new PointingDetectionConfig();
        public PointingDetectionConfig pointingDetection => settings != null ? settings.pointingDetection : FallbackPointingDetection;

        public OneEuroParams cursorFilter => settings != null ? settings.cursorFilter : new OneEuroParams(0.3f, 0.4f, 0.6f);

        static readonly UvOutlierGateConfig FallbackOutlierGate = new UvOutlierGateConfig();
        public UvOutlierGateConfig outlierGate => settings != null ? settings.outlierGate : FallbackOutlierGate;

        static readonly CursorStabilizerConfig FallbackCursorStabilizer = new CursorStabilizerConfig();
        public CursorStabilizerConfig cursorStabilizer => settings != null ? settings.cursorStabilizer : FallbackCursorStabilizer;

        public ActiveUserMode activeUserMode => settings != null ? settings.activeUserMode : ActiveUserMode.CentralPointing;
        public float closestDepthStealMarginMeters => settings != null ? settings.closestDepthStealMarginMeters : 0.25f;
        public float closestMinHoldSeconds => settings != null ? settings.closestMinHoldSeconds : 1f;
        public float maxHoverZ => settings != null ? settings.maxHoverZ : 2.5f;
        public float maxSelectZ => settings != null ? settings.maxSelectZ : 1.5f;
        static readonly AnimationCurve FallbackDepthProximityCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        public AnimationCurve depthProximityCurve =>
            settings != null && settings.depthProximityCurve != null && settings.depthProximityCurve.length > 0
                ? settings.depthProximityCurve
                : FallbackDepthProximityCurve;
        public bool overrideBackoutZ => settings != null && settings.overrideBackoutZ;
        public float maxBackoutZOverride => settings != null ? settings.maxBackoutZOverride : 2.0f;

        /// <summary>
        /// Back-out depth line (meters): the active user stepping back past this Z (farther from the
        /// wall) backs out of an open overlay or an auto-advancing slide. Defaults to halfway between
        /// <see cref="maxSelectZ"/> and <see cref="maxHoverZ"/> unless <see cref="overrideBackoutZ"/> is set.
        /// </summary>
        public float MaxBackoutZ => overrideBackoutZ ? maxBackoutZOverride : (maxSelectZ + maxHoverZ) * 0.5f;

        public float hoverExitMarginMeters => settings != null ? settings.hoverExitMarginMeters : 0.2f;
        public float stealMarginMeters => settings != null ? settings.stealMarginMeters : 0.3f;
        public float minHoldSeconds => settings != null ? settings.minHoldSeconds : 1.5f;
        public float activeLossGraceSeconds => settings != null ? settings.activeLossGraceSeconds : 0.7f;
        public float candidateMinPointSeconds => settings != null ? settings.candidateMinPointSeconds : 0.3f;
        public float userLostGraceSeconds => settings != null ? settings.userLostGraceSeconds : 1f;
        public bool showInactiveCursors => settings == null || settings.showInactiveCursors;
        public bool inactiveRequiresPointing => settings != null && settings.inactiveRequiresPointing;
        public float cursorHoldSeconds => settings != null ? settings.cursorHoldSeconds : 0.4f;
        public float cursorFadeInSeconds => settings != null ? settings.cursorFadeInSeconds : 0.15f;
        public float cursorFadeOutSeconds => settings != null ? settings.cursorFadeOutSeconds : 0.5f;

        static readonly Color[] FallbackUserPalette =
        {
            new Color(0.25f, 0.8f, 1f),
            new Color(1f, 0.4f, 0.75f),
            new Color(0.6f, 1f, 0.35f),
            new Color(1f, 0.8f, 0.25f),
            new Color(0.7f, 0.55f, 1f),
            new Color(1f, 0.55f, 0.3f),
        };
        public Color[] userPalette => settings != null ? settings.userPalette : FallbackUserPalette;

        public class PointerState
        {
            public int UserId;
            public IPointingSolver Solver;
            public readonly OneEuroFilterVector2 UvFilter = new OneEuroFilterVector2();
            public readonly UvOutlierGate OutlierGate = new UvOutlierGate();
            /// <summary>dt accumulated across frames whose samples never reached the UV filter (discarded, absent, or staircase repeats), so the filter's speed estimate stays honest.</summary>
            public float PendingFilterDt;
            /// <summary>dt accumulated between outlier-gate evaluations, for the gate's history aging.</summary>
            public float PendingGateDt;
            /// <summary>Previous frame's raw ScreenUV; bit-identical UV means no new sensor information (held joints).</summary>
            public Vector2 LastRawUv;
            public bool HasLastRawUv;
            /// <summary>This frame's fresh sample was rejected by the outlier gate.</summary>
            public bool LastSampleDiscarded;
            /// <summary>The UV One Euro filter consumed a sample this frame.</summary>
            public bool FilterUpdatedThisFrame;
            /// <summary>Spring-smoothed cursor position; what views and hit-testing consume.</summary>
            public Vector2 DisplayUv;
            public Vector2 DisplayUvVelocity;
            /// <summary>0 = moving, 1 = fully at rest (extra-heavy spring engaged).</summary>
            public float Rest01;
            /// <summary>Display-only magnetism toward a hovered hotspot, written by the slideshow layer; expires if not refreshed.</summary>
            public Vector2 MagnetUv;
            public float MagnetWeight;
            public float MagnetSetTime = float.NegativeInfinity;
            /// <summary>Cursor look wanted by the hotspot aligned with this cursor, written by the slideshow layer; expires (to BeckonForward) if not refreshed.</summary>
            public CursorKind HoveredCursorKind;
            public float HotspotKindSetTime = float.NegativeInfinity;
            public PointerCursorView View;
            public AimSample Sample;
            public float LastSeenTime;
            public float LastPointingTime = float.NegativeInfinity;
            public float PointingDuration;
            public float ActiveSince;
            public float TimeSinceUV = float.PositiveInfinity;
            public Vector2 Uv;
            public bool HasUv;
            public float Alpha;
            public float Centrality = float.PositiveInfinity;
            /// <summary>Room-space body reference from the pointing solver (X drives centrality, Z drives distance-to-screen).</summary>
            public Vector3 BodyPosition;
            public bool HasBody;
            /// <summary>Monotonic arrival order stamped once on creation; lower = seen earlier. Survives Nuitrack id recycling, unlike UserId. Used by the FirstSeenInHover selector.</summary>
            public long FirstSeenArrival;
        }

        /// <summary>Reserved id for the synthetic MouseOverride pointer (Nuitrack user ids start at 1).</summary>
        const int MouseUserId = 0;

        readonly Dictionary<int, PointerState> states = new Dictionary<int, PointerState>();
        readonly Dictionary<int, UserData> presentUsers = new Dictionary<int, UserData>();
        readonly List<int> removalScratch = new List<int>();
        long nextArrival = 0;

        IActiveUserSelector activeSelector;
        PointingMode lastPointingMode;
        NuitrackInputSource lastInputSource;
        ActiveUserMode lastActiveUserMode;
        PointerCursorMode lastCursorMode;
        InteractionSettings lastSettings;
        VenueSettings lastVenue;

        public IReadOnlyDictionary<int, PointerState> States => states;
        public int ActiveUserId { get; private set; } = -1;

        /// <summary>
        /// External visibility gate raised by the slideshow layer: while true, every cursor fades
        /// out (using the normal fade-out timing) regardless of tracking. The slideshow sets it
        /// during slide transitions so the cursor doesn't linger over the transition video / black,
        /// and clears it to restore normal per-user visibility. Runtime-only, not serialized.
        /// </summary>
        [System.NonSerialized] public bool SuppressCursors;

        readonly List<Vector2> hotspotLerpPoints = new List<Vector2>();
        readonly List<Vector3> hotspotLerpZonesU = new List<Vector3>();
        float hotspotLerpPointsSetTime = float.NegativeInfinity;

        /// <summary>
        /// Current slide's interactable hotspot hover points (screen UV), written by the slideshow
        /// layer each Idle frame for the SpineHotspotLerp mode (mirroring the magnetism write-back).
        /// Stored in the caller's order — the slide's interactable hotspots in hierarchy order —
        /// so lerp-point k, hit-test zone k, and bottom-row slot k are always the same hotspot.
        /// <paramref name="zonesU"/> pairs 1:1: the effective floor zones (normalized screen X:
        /// x = min, y = center, z = max) the snap influence works within, matching the hit-test's
        /// hover zones; null lets the solver derive zones from the points themselves. Expires if
        /// not refreshed (transitions, overlays, sleep), which drops that mode back to plain
        /// spine pointing.
        /// </summary>
        public void SetHotspotLerpPoints(IReadOnlyList<Vector2> pointsUv, IReadOnlyList<Vector3> zonesU = null)
        {
            hotspotLerpPoints.Clear();
            if (pointsUv != null)
                for (int i = 0; i < pointsUv.Count; i++)
                    hotspotLerpPoints.Add(pointsUv[i]);
            hotspotLerpZonesU.Clear();
            if (zonesU != null)
                for (int i = 0; i < zonesU.Count; i++)
                    hotspotLerpZonesU.Add(zonesU[i]);
            hotspotLerpPointsSetTime = Time.time;
        }

        void Awake()
        {
            if (settings == null)
                Debug.LogWarning("[UserPointerManager] No InteractionSettings asset assigned — using built-in defaults.", this);
            if (venue == null)
                Debug.LogWarning("[UserPointerManager] No VenueSettings asset assigned — using built-in defaults.", this);
            lastPointingMode = pointingMode;
            lastInputSource = inputSource;
            lastActiveUserMode = activeUserMode;
            lastCursorMode = cursorMode;
            lastSettings = settings;
            lastVenue = venue;
            activeSelector = BuildActiveSelector();
        }

        void Update()
        {
            float dt = Time.deltaTime;
            float now = Time.time;

            ApplyModeSwitches();

            // Both mouse-driven modes share the same synthetic-user path: no sensor, no
            // floor-calibration warmup, and the single mouse user is force-activated immediately.
            bool mouseOverride = pointingMode == PointingMode.MouseOverride
                              || pointingMode == PointingMode.MouseOverrideWithDistance;
            bool calibrated = calibrator != null && calibrator.IsCalibrated;

            // MouseOverride drives the cursor straight from the mouse, so it needs neither the
            // sensor nor the floor-calibration warmup — it's interactive on the first frame.
            // Every other mode must wait for a calibrated room frame before it can aim.
            if (!mouseOverride && (!calibrated || screen == null))
            {
                FadeAllCursors(dt);
                return;
            }

            Matrix4x4 roomFromSensor = calibrated ? calibrator.RoomFromSensor : Matrix4x4.identity;
            float lateralOffset = screen != null ? screen.screenLateralOffsetMeters : 0f;

            presentUsers.Clear();
            if (mouseOverride)
            {
                // One synthetic user, independent of Nuitrack — its solver ignores the skeleton.
                if (!states.ContainsKey(MouseUserId))
                    states[MouseUserId] = CreateState(MouseUserId, now);
            }
            else if (inputSource == NuitrackInputSource.NuitrackRecording)
            {
                // Replay: reconstructed users from the recording player stand in for the live
                // sensor; the player (execution order -90) has already advanced this frame.
                if (recordingPlayer != null)
                {
                    foreach (UserData user in recordingPlayer.Users)
                        if (user != null)
                            presentUsers[user.ID] = user;
                }
            }
            else if (NuitrackManager.sensorsData != null && NuitrackManager.sensorsData.Count > 0)
            {
                foreach (UserData user in NuitrackManager.sensorsData[0].Users)
                    if (user != null)
                        presentUsers[user.ID] = user;
            }

            foreach (var kv in presentUsers)
                if (!states.ContainsKey(kv.Key))
                    states[kv.Key] = CreateState(kv.Key, now);

            // Hover points for the SpineHotspotLerp mode expire like the magnetism channel when
            // the slideshow stops refreshing them (transitions, overlays, sleep), so the mode
            // falls back to plain spine pointing outside Idle.
            IReadOnlyList<Vector2> lerpPoints =
                hotspotLerpPoints.Count > 0 && now - hotspotLerpPointsSetTime < 0.1f ? hotspotLerpPoints : null;
            IReadOnlyList<Vector3> lerpZones =
                lerpPoints != null && hotspotLerpZonesU.Count == lerpPoints.Count ? hotspotLerpZonesU : null;

            removalScratch.Clear();
            foreach (var kv in states)
            {
                PointerState st = kv.Value;
                bool isMouseUser = mouseOverride && kv.Key == MouseUserId;
                presentUsers.TryGetValue(kv.Key, out UserData user);
                if (user != null || isMouseUser)
                    st.LastSeenTime = now;
                else if (now - st.LastSeenTime > userLostGraceSeconds)
                {
                    removalScratch.Add(kv.Key);
                    continue;
                }

                st.Sample = st.Solver.Update(new PointingFrame(user, dt, roomFromSensor, screen, maxHoverZ, maxSelectZ,
                                                               RoomXAtLeftEdgeMeters, RoomXAtRightEdgeMeters, lerpPoints,
                                                               kv.Key == ActiveUserId, lerpZones));
                st.HasBody = st.Solver.HasBody;
                st.BodyPosition = st.Solver.BodyPosition;

                st.PointingDuration = st.Sample.IsPointing ? st.PointingDuration + dt : 0f;
                if (st.Sample.IsPointing)
                    st.LastPointingTime = now;

                st.Centrality = st.HasBody
                    ? Mathf.Abs(st.BodyPosition.x - lateralOffset)
                    : float.PositiveInfinity;

                st.PendingFilterDt += dt;
                st.PendingGateDt += dt;
                st.LastSampleDiscarded = false;
                st.FilterUpdatedThisFrame = false;

                if (st.Sample.HasScreenUV)
                {
                    // Bit-identical raw UV means the joints were held (no new sensor frame),
                    // so there is no new information: skip the gate and filter so the One
                    // Euro never sees the 30 Hz staircase. Extrapolated joints move every
                    // frame and still flow through.
                    bool newSample = !st.HasLastRawUv || st.Sample.ScreenUV != st.LastRawUv;
                    st.LastRawUv = st.Sample.ScreenUV;
                    st.HasLastRawUv = true;

                    if (newSample)
                    {
                        if (st.OutlierGate.Accept(st.Sample.ScreenUV, st.PendingGateDt, outlierGate))
                        {
                            bool wasInitialized = st.UvFilter.IsInitialized;
                            Vector2 prevFiltered = st.Uv;
                            st.Uv = st.UvFilter.Filter(st.Sample.ScreenUV, st.PendingFilterDt, cursorFilter);
                            st.FilterUpdatedThisFrame = true;

                            if (!wasInitialized)
                            {
                                // (Re)acquire: snap the spring so the cursor doesn't glide across the screen.
                                st.DisplayUv = st.Uv;
                                st.DisplayUvVelocity = Vector2.zero;
                                st.Rest01 = 0f;
                            }
                            else
                            {
                                float speed = (st.Uv - prevFiltered).magnitude / Mathf.Max(st.PendingFilterDt, 1e-4f);
                                UpdateRestState(st, speed, st.PendingFilterDt);
                            }
                            st.PendingFilterDt = 0f;
                        }
                        else
                        {
                            // Discarded outlier: the cursor holds its last position but stays alive.
                            st.LastSampleDiscarded = true;
                        }
                        st.PendingGateDt = 0f;
                    }

                    st.HasUv = true;
                    st.TimeSinceUV = 0f;
                }
                else
                {
                    st.TimeSinceUV += dt;
                    if (st.TimeSinceUV > cursorHoldSeconds)
                    {
                        // Reacquire snaps instead of gliding across the screen.
                        st.UvFilter.Reset();
                        st.OutlierGate.Reset();
                        st.PendingFilterDt = 0f;
                        st.PendingGateDt = 0f;
                        st.HasLastRawUv = false;
                    }
                }

                // Render-rate spring chases the sensor-cadence filtered target, so the
                // cursor moves smoothly at full frame rate from ~30 Hz data.
                if (st.HasUv)
                {
                    float smoothTime = Mathf.Lerp(cursorStabilizer.smoothTime, cursorStabilizer.restSmoothTime, st.Rest01);
                    st.DisplayUv = Vector2.SmoothDamp(st.DisplayUv, st.Uv, ref st.DisplayUvVelocity,
                                                      smoothTime, float.PositiveInfinity, dt);
                }
            }
            foreach (int id in removalScratch)
                RemoveState(id);

            if (mouseOverride)
            {
                // Exactly one (synthetic) user; make it active at once so the cursor is live
                // immediately, bypassing the candidate-dwell the selectors impose.
                if (ActiveUserId != MouseUserId && states.TryGetValue(MouseUserId, out PointerState mouseState))
                {
                    ActiveUserId = MouseUserId;
                    mouseState.ActiveSince = now;
                }
            }
            else
            {
                UpdateActiveUser(now);
            }
            DriveViews(dt);
        }

        /// <summary>Apply live changes to the pointing/active-user dropdowns: rebuild solvers / swap the selector.</summary>
        void ApplyModeSwitches()
        {
            if (settings != lastSettings || venue != lastVenue)
            {
                // A whole settings asset was swapped at runtime: existing solvers captured
                // config references from the old asset, so rebuild everything from scratch.
                lastSettings = settings;
                lastVenue = venue;
                lastPointingMode = pointingMode;
                lastInputSource = inputSource;
                lastCursorMode = cursorMode;
                ClearAllStates();
            }
            if (pointingMode != lastPointingMode)
            {
                lastPointingMode = pointingMode;
                // Rebuild from scratch on a mode change: solvers differ, and MouseOverride's
                // synthetic user must not linger when leaving (nor stale skeletons when entering).
                ClearAllStates();
            }
            if (inputSource != lastInputSource)
            {
                lastInputSource = inputSource;
                // Live and recorded skeletons must never blend in one solver/filter history.
                ClearAllStates();
            }
            if (cursorMode != lastCursorMode)
            {
                lastCursorMode = cursorMode;
                // The prefab choice and the simple-mode flag are baked into each instantiated
                // view at CreateState time, so a live cursor-mode change must rebuild them.
                ClearAllStates();
            }
            if (activeSelector == null || activeUserMode != lastActiveUserMode)
            {
                lastActiveUserMode = activeUserMode;
                activeSelector = BuildActiveSelector();
            }
        }

        IPointingSolver BuildSolver() => pointingMode switch
        {
            PointingMode.JointBoundsCenter => new JointBoundsPointingSolver(jointFilter, horizontalPointing),
            PointingMode.SpineHorizontal => new SpinePointingSolver(jointFilter, horizontalPointing),
            PointingMode.SpineHotspotLerp => new HotspotLerpPointingSolver(jointFilter, horizontalPointing, hotspotLerp),
            PointingMode.BoxCursor => new BoxCursorPointingSolver(jointFilter, boxCursor),
            PointingMode.MouseOverride => new MouseOverridePointingSolver(),
            PointingMode.MouseOverrideWithDistance => new MouseOverrideWithDistancePointingSolver(horizontalPointing),
            _ => new PointingArmSolver(jointFilter, rayModel, pointingDetection),
        };

        IActiveUserSelector BuildActiveSelector() => activeUserMode switch
        {
            ActiveUserMode.ClosestToScreen => new ClosestToScreenSelector(this),
            ActiveUserMode.CentralClosestZone => new CentralClosestZoneSelector(this),
            ActiveUserMode.SingleUser => new SingleUserSelector(),
            ActiveUserMode.FirstSeenInHover => new FirstSeenInHoverSelector(this),
            _ => new CentralPointingSelector(this),
        };

        /// <summary>
        /// Rest detector with speed hysteresis: deliberate motion snaps the cursor out of
        /// the rest hold immediately; near-stillness blends it in over restBlendSeconds.
        /// </summary>
        void UpdateRestState(PointerState st, float filteredSpeed, float sampleDt)
        {
            if (cursorStabilizer.restSpeedEnter <= 0f)
            {
                st.Rest01 = 0f;
                return;
            }

            if (filteredSpeed > cursorStabilizer.restSpeedExit)
                st.Rest01 = 0f;
            else if (filteredSpeed < cursorStabilizer.restSpeedEnter)
                st.Rest01 = Mathf.MoveTowards(st.Rest01, 1f, sampleDt / Mathf.Max(cursorStabilizer.restBlendSeconds, 1e-3f));
            // In the hysteresis band: hold the current rest level.
        }

        PointerState CreateState(int id, float now)
        {
            var st = new PointerState { UserId = id, LastSeenTime = now, FirstSeenArrival = nextArrival++ };
            st.Solver = BuildSolver();
            bool wantsAnimated = cursorMode == PointerCursorMode.Animated || cursorMode == PointerCursorMode.AnimatedSimple;
            PointerCursorView prefab = wantsAnimated && animatedCursorPrefab != null
                ? animatedCursorPrefab
                : cursorPrefab;
            if (prefab != null && cursorCanvas != null)
            {
                st.View = Instantiate(prefab, cursorCanvas);
                st.View.name = $"PointerCursor_User{id}";
                st.View.Init(cursorCanvas);
                st.View.SetSimpleMode(cursorMode == PointerCursorMode.Simple);
                st.View.SetAnimatedSimpleMode(cursorMode == PointerCursorMode.AnimatedSimple);
                st.View.SetAlpha(0f);
                if (userPalette != null && userPalette.Length > 0)
                {
                    int paletteIndex = ((id - 1) % userPalette.Length + userPalette.Length) % userPalette.Length;
                    st.View.SetUserTint(userPalette[paletteIndex]);
                }
            }
            return st;
        }

        void RemoveState(int id)
        {
            if (states.TryGetValue(id, out PointerState st) && st.View != null)
                Destroy(st.View.gameObject);
            states.Remove(id);
            if (ActiveUserId == id)
                ActiveUserId = -1;
        }

        void ClearAllStates()
        {
            foreach (PointerState st in states.Values)
                if (st.View != null)
                    Destroy(st.View.gameObject);
            states.Clear();
            ActiveUserId = -1;
        }

        void UpdateActiveUser(float now)
        {
            if (activeSelector == null)
                activeSelector = BuildActiveSelector();

            int newId = activeSelector.Select(states, ActiveUserId, now);
            if (newId != ActiveUserId)
            {
                ActiveUserId = newId;
                if (newId >= 0 && states.TryGetValue(newId, out PointerState st))
                    st.ActiveSince = now;
            }
        }

        void DriveViews(float dt)
        {
            foreach (var kv in states)
            {
                PointerState st = kv.Value;
                if (st.View == null)
                    continue;

                bool isActive = kv.Key == ActiveUserId;
                bool visible = st.HasUv && st.TimeSinceUV <= cursorHoldSeconds;
                if (SuppressCursors)
                {
                    // Slideshow transition in progress: fade every cursor out regardless of tracking.
                    visible = false;
                }
                else if (!isActive)
                {
                    if (!showInactiveCursors)
                        visible = false;
                    else if (inactiveRequiresPointing && !st.Sample.IsPointing)
                        visible = false;
                }

                float target = visible ? 1f : 0f;
                float speed = target > st.Alpha
                    ? 1f / Mathf.Max(cursorFadeInSeconds, 1e-3f)
                    : 1f / Mathf.Max(cursorFadeOutSeconds, 1e-3f);
                st.Alpha = Mathf.MoveTowards(st.Alpha, target, speed * dt);

                st.View.SetActive(isActive);
                st.View.SetAlpha(st.Alpha);
                st.View.SetProximity(DepthProximity01(st));
                st.View.SetBackoutProximity(DepthBackoutProximity01(st));
                // While the slideshow suppresses cursors (transition fade-out), freeze the drawn
                // position and variant so the cursor fades away in place — the magnet /
                // hotspot-lerp / kind writebacks expire mid-fade and would otherwise retarget
                // it while still visible. Suppression outlasts the fade, so position resumes
                // only once the cursor is fully transparent.
                if (!SuppressCursors)
                {
                    // Hovered hotspot kind expires like magnetism when the slideshow stops refreshing it
                    // (overlays / non-Idle), so the animated cursor drops back to its neutral variant.
                    bool kindFresh = Time.time - st.HotspotKindSetTime < 0.1f;
                    st.View.SetCursorKind(kindFresh ? st.HoveredCursorKind : CursorKind.BeckonForward);
                    if (st.HasUv)
                    {
                        Vector2 shown = st.DisplayUv;
                        // Display-only magnetism toward a hovered hotspot; stale data expires
                        // automatically when the slideshow layer stops refreshing it.
                        if (st.MagnetWeight > 0f && Time.time - st.MagnetSetTime < 0.1f)
                            shown = Vector2.Lerp(shown, st.MagnetUv, st.MagnetWeight);
                        st.View.SetUV(shown);
                    }
                }
            }
        }

        /// <summary>
        /// 0..1 depth progress for the inner-dot growth: 0 at (or beyond) the Hover-zone distance
        /// (far), 1 at (or within) the Select-zone distance (close). No body (e.g. MouseOverride)
        /// reports fully close so the dev cursor shows a full dot. The linear Z progress is
        /// remapped through <see cref="depthProximityCurve"/> before it reaches any consumer.
        /// </summary>
        public float DepthProximity01(PointerState st)
        {
            float t = 1f; // no body (MouseOverride) / degenerate span → fully close
            if (st != null && st.HasBody)
            {
                float zSpan = maxHoverZ - maxSelectZ;
                if (Mathf.Abs(zSpan) >= 1e-4f)
                    t = Mathf.Clamp01((maxHoverZ - st.BodyPosition.z) / zSpan);
            }
            return Mathf.Clamp01(depthProximityCurve.Evaluate(t));
        }

        /// <summary>
        /// 0..1 back-out progress for the Backup cursor's fill (Overlay / auto-advance hold):
        /// 0 at (or within) the Select line, 1 at (or past) the back-out line. No body reports 0 (a dev
        /// mouse can't back out). (Wall at negative Z, so a larger z is farther from the wall.)
        /// </summary>
        public float DepthBackoutProximity01(PointerState st)
        {
            if (st == null || !st.HasBody)
                return 0f;
            float zSpan = MaxBackoutZ - maxSelectZ;
            if (Mathf.Abs(zSpan) < 1e-4f)
                return 0f;
            return Mathf.Clamp01((st.BodyPosition.z - maxSelectZ) / zSpan);
        }

        void FadeAllCursors(float dt)
        {
            foreach (PointerState st in states.Values)
            {
                st.Alpha = Mathf.MoveTowards(st.Alpha, 0f, dt / Mathf.Max(cursorFadeOutSeconds, 1e-3f));
                if (st.View != null)
                    st.View.SetAlpha(st.Alpha);
            }
        }
    }
}
