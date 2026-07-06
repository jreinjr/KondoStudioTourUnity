using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using Kondo.Core;

namespace Kondo.Pointing
{
    /// <summary>
    /// Geometry of the virtual floor buttons: a row of bounded pads laid out across room X,
    /// centered on a Z line (the Select line by default). Pad centers are placed in SCREEN
    /// order (button 0 = leftmost on screen), inverting the horizontal-pointing X mapping so
    /// the existing on-site edge calibration serves both systems.
    /// </summary>
    [Serializable]
    public class FloorButtonConfig
    {
        [Tooltip("Number of floor buttons, mapped 1:1 by index to the slide's hotspots (screen order, left to right).")]
        [Min(1)] public int buttonCount = 5;

        [Tooltip("Center the button row on the pointer manager's Select Z line (recommended: back-out and proximity visuals key off the same line). Disable to set an explicit Z below.")]
        public bool lineZFollowsSelectZ = true;

        [Tooltip("Explicit room-space Z (meters) of the button row center when not following the Select line.")]
        public float lineZMeters = 1.5f;

        [Tooltip("Pad extent across room X, in meters.")]
        [Min(0.05f)] public float padWidthMeters = 0.5f;

        [Tooltip("Pad extent along room Z, in meters (bounded pad: stepping past it steps OFF the button).")]
        [Min(0.05f)] public float padDepthMeters = 0.5f;

        [Tooltip("Occupancy hysteresis: once on a pad, the user stays 'on' until they leave the pad grown by this margin on all sides, so edge jitter doesn't flick occupancy.")]
        [Min(0f)] public float exitMarginMeters = 0.15f;

        [Tooltip("Seconds the user must stand on a pad before it fires (the settle delay).")]
        [Min(0.05f)] public float settleSeconds = 0.25f;

        [Tooltip("Back-out radius (meters) around a pad's center: while an overlay is open or an auto-advance slide holds, stepping outside this radius — in ANY direction — backs out. Replaces the backward-only back-out line in the FloorButtons model.")]
        [Min(0.1f)] public float backoutRadiusMeters = 0.75f;

        [Tooltip("Approach-highlight radius (meters), measured from the pad RECTANGLE edge (not its center): the preview pad's on-screen highlight is invisible at this distance and fades up to the full preview alpha exactly at the pad edge, where stepping on selects.")]
        [Min(0.05f)] public float highlightRadiusMeters = 1.0f;

        [Tooltip("Spread the pad centers across the pointer manager's horizontalPointing X range (with its flip), so the cursor calibration positions the buttons too. Disable to use the explicit edges below.")]
        public bool edgesFollowHorizontalPointing = true;

        [Tooltip("Room-space X (meters) under the LEFT screen edge, used when not following the horizontal-pointing config. Already in screen order (any mirror baked in).")]
        public float roomXAtScreenLeftMeters = 1.5f;

        [Tooltip("Room-space X (meters) under the RIGHT screen edge, used when not following the horizontal-pointing config.")]
        public float roomXAtScreenRightMeters = -1.5f;
    }

    /// <summary>
    /// Tracks the active user's room-space position against the virtual floor buttons and
    /// exposes per-button occupancy, arming (a button only fires after the user has been seen
    /// OFF it — step off, step on), and the preview button (the pad the user is laterally
    /// aligned with while approaching). Pure geometry: knows nothing about slides or hotspots;
    /// the slideshow controller maps button index to hotspot index.
    /// Dev fallback with no tracked body: holding the 1-5 digit keys simulates standing on the
    /// corresponding pad (releasing = stepping off), exercising the arming rule naturally.
    /// </summary>
    public class FloorButtonTracker : MonoBehaviour
    {
        [Tooltip("Supplies the active user's room-space body position and the shared Z/X calibration.")]
        public UserPointerManager pointerManager;

        [Header("Settings")]
        [Tooltip("Project-wide interaction behavior; the pad geometry lives in its Floor Buttons block.")]
        public InteractionSettings settings;

        static readonly FloorButtonConfig FallbackConfig = new FloorButtonConfig();
        public FloorButtonConfig config => settings != null ? settings.floorButtons : FallbackConfig;
        public bool drawGizmos => settings == null || settings.drawFloorButtonGizmos;

        void Awake()
        {
            if (settings == null)
                Debug.LogWarning("[FloorButtonTracker] No InteractionSettings asset assigned — using built-in defaults.", this);
        }

        bool[] occupied = new bool[0];
        bool[] armed = new bool[0];
        bool hasBody;
        bool simulated;
        Vector3 bodyPosition;

        /// <summary>Number of buttons (config.buttonCount).</summary>
        public int Count => config.buttonCount;

        /// <summary>A real tracked body, or the digit-key simulation, is supplying occupancy.</summary>
        public bool HasBody => hasBody || simulated;

        /// <summary>Room-space Z of the button row center.</summary>
        public float LineZ => config.lineZFollowsSelectZ && pointerManager != null
            ? pointerManager.maxSelectZ
            : config.lineZMeters;

        public bool IsOccupied(int index) => index >= 0 && index < occupied.Length && occupied[index];
        public bool IsArmed(int index) => index >= 0 && index < armed.Length && armed[index];

        public bool AnyOccupied
        {
            get
            {
                for (int i = 0; i < occupied.Length; i++)
                    if (occupied[i])
                        return true;
                return false;
            }
        }

        /// <summary>
        /// The pad the approaching user is laterally aligned with (nearest center, clamped to
        /// the edge pads like the horizontal cursor pins at the screen edge), or -1 when there
        /// is no body, a pad is occupied, or the user is beyond the approach (hover) zone.
        /// </summary>
        public int PreviewIndex { get; private set; } = -1;

        /// <summary>Body present, no pad occupied, and within the approach (hover-Z) zone.</summary>
        public bool InApproachZone { get; private set; }

        /// <summary>
        /// The pad the user is laterally aligned with (same nearest-center rule as
        /// <see cref="PreviewIndex"/>) but WITHOUT the hover-Z gate, or -1 when there is no
        /// body or a pad is occupied. The approach-highlight fade keys off this so it can
        /// start at the highlight radius even when that reaches beyond the hover line.
        /// </summary>
        public int NearestPadIndex { get; private set; } = -1;

        /// <summary>
        /// Whether the interacting user is still within the back-out radius of pad
        /// <paramref name="index"/> (or of ANY pad when index is -1) — any-direction distance
        /// from the pad center. Null when neither a real body nor the key simulation supplies
        /// a position (mouse-only), i.e. no back-out signal; in the key simulation a held key
        /// counts as standing on that pad.
        /// </summary>
        public bool? WithinBackoutRadius(int index)
        {
            if (hasBody)
            {
                if (index >= 0)
                    return DistanceToPadCenter(index) <= config.backoutRadiusMeters;
                for (int i = 0; i < Count; i++)
                    if (DistanceToPadCenter(i) <= config.backoutRadiusMeters)
                        return true;
                return false;
            }
            if (simulated)
                return index >= 0 ? IsOccupied(index) : AnyOccupied;
            return null;
        }

        float DistanceToPadCenter(int index)
        {
            float dx = bodyPosition.x - PadCenterX(index);
            float dz = bodyPosition.z - LineZ;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Planar XZ distance from the body to pad <paramref name="index"/>'s rectangle (0 when on/over it).</summary>
        float DistanceToPadRect(int index)
        {
            float dx = Mathf.Max(0f, Mathf.Abs(bodyPosition.x - PadCenterX(index)) - config.padWidthMeters * 0.5f);
            float dz = Mathf.Max(0f, Mathf.Abs(bodyPosition.z - LineZ) - config.padDepthMeters * 0.5f);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// Continuous approach-highlight strength for pad <paramref name="index"/>: 0 at/beyond
        /// highlightRadiusMeters from the pad rectangle, 1 at the rectangle edge (the point of
        /// selection) and while occupied (real or key-simulated). 0 with no body. Pure geometry
        /// per pad — the single-preview policy lives in the slideshow controller.
        /// </summary>
        public float HighlightStrength01(int index)
        {
            if (index < 0 || index >= Count)
                return 0f;
            if (IsOccupied(index))
                return 1f; // occupant holds full preview; the settle dwell brightens from there
            if (!hasBody)
                return 0f;
            return Mathf.Clamp01(1f - DistanceToPadRect(index) / Mathf.Max(0.05f, config.highlightRadiusMeters));
        }

        /// <summary>Disarm every button: each must see the user OFF it before it can fire again. Called by the slideshow on every slide entry.</summary>
        public void RearmAll()
        {
            for (int i = 0; i < armed.Length; i++)
                armed[i] = false;
        }

        /// <summary>Room-space X of pad <paramref name="index"/>'s center (screen order: 0 = leftmost on screen).</summary>
        public float PadCenterX(int index)
        {
            int n = Mathf.Max(1, config.buttonCount);
            float u = (index + 0.5f) / n; // screen-space fraction, 0 = left edge
            float left, right;
            if (config.edgesFollowHorizontalPointing && pointerManager != null)
            {
                // Invert the cursor mapping (room X -> U with optional flip) so button order
                // matches label order on screen. The X edges are venue calibration on the manager.
                float t = pointerManager.horizontalPointing.flipX ? 1f - u : u;
                return Mathf.Lerp(pointerManager.RoomXAtLeftEdgeMeters, pointerManager.RoomXAtRightEdgeMeters, t);
            }
            left = config.roomXAtScreenLeftMeters;
            right = config.roomXAtScreenRightMeters;
            return Mathf.Lerp(left, right, u);
        }

        void Update()
        {
            EnsureArrays();

            bool hadRealBody = hasBody;
            ResolveBody();
            Keyboard kb = Keyboard.current;

            if (hasBody)
            {
                simulated = false;
                if (!hadRealBody)
                {
                    // A freshly (re)acquired skeleton may already be standing on a pad — it must
                    // be seen OFF the pad before that pad can fire.
                    for (int i = 0; i < armed.Length; i++)
                        armed[i] = false;
                }
                UpdateGeometricOccupancy();
                for (int i = 0; i < occupied.Length; i++)
                    if (!occupied[i])
                        armed[i] = true; // seen off the pad: it may fire on the next step-on
            }
            else if (kb != null)
            {
                // Dev simulation: a held digit key = standing on that pad; unheld = off it (so
                // the arming rule is exercised naturally between presses).
                simulated = false;
                for (int i = 0; i < occupied.Length; i++)
                {
                    bool held = i < 9 && DigitKey(kb, i).isPressed;
                    occupied[i] = held;
                    if (held)
                        simulated = true;
                    else
                        armed[i] = true;
                }
            }
            else
            {
                simulated = false;
                for (int i = 0; i < occupied.Length; i++)
                    occupied[i] = false;
            }

            UpdatePreview();
        }

        void EnsureArrays()
        {
            int n = Mathf.Max(1, config.buttonCount);
            if (occupied.Length != n)
            {
                occupied = new bool[n];
                armed = new bool[n]; // fresh buttons start disarmed: user must be seen off them first
            }
        }

        void ResolveBody()
        {
            hasBody = false;
            if (pointerManager != null && pointerManager.ActiveUserId >= 0 &&
                pointerManager.States.TryGetValue(pointerManager.ActiveUserId, out var st) &&
                st.HasBody)
            {
                hasBody = true;
                bodyPosition = st.BodyPosition;
            }
        }

        static KeyControl DigitKey(Keyboard kb, int index) => index switch
        {
            0 => kb.digit1Key,
            1 => kb.digit2Key,
            2 => kb.digit3Key,
            3 => kb.digit4Key,
            4 => kb.digit5Key,
            5 => kb.digit6Key,
            6 => kb.digit7Key,
            7 => kb.digit8Key,
            8 => kb.digit9Key,
            _ => kb.digit9Key,
        };

        void UpdateGeometricOccupancy()
        {
            float halfW = config.padWidthMeters * 0.5f;
            float halfD = config.padDepthMeters * 0.5f;
            float margin = config.exitMarginMeters;
            float lineZ = LineZ;
            float x = bodyPosition.x;
            float z = bodyPosition.z;

            // Pass 1: which pads is the body inside (enter rect, or exit rect if already on)?
            // With the exit margin, neighboring exit rects can overlap; keep the pad already
            // held, else take the nearest center, so exactly one pad is occupied at a time.
            int keep = -1;
            int nearest = -1;
            float nearestDist = float.MaxValue;
            for (int i = 0; i < occupied.Length; i++)
            {
                float grow = occupied[i] ? margin : 0f;
                float dx = Mathf.Abs(x - PadCenterX(i));
                float dz = Mathf.Abs(z - lineZ);
                bool inside = dx <= halfW + grow && dz <= halfD + grow;
                if (!inside)
                    continue;
                if (occupied[i] && keep < 0)
                    keep = i;
                if (dx < nearestDist)
                {
                    nearestDist = dx;
                    nearest = i;
                }
            }
            int on = keep >= 0 ? keep : nearest;
            for (int i = 0; i < occupied.Length; i++)
                occupied[i] = i == on;
        }

        void UpdatePreview()
        {
            PreviewIndex = -1;
            NearestPadIndex = -1;
            InApproachZone = false;

            if (simulated || !hasBody || AnyOccupied || pointerManager == null)
                return;

            int best = 0;
            float bestDist = float.MaxValue;
            for (int i = 0; i < occupied.Length; i++)
            {
                float d = Mathf.Abs(bodyPosition.x - PadCenterX(i));
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            NearestPadIndex = best; // clamps to the edge pads, like the cursor pinning at the screen edge

            if (bodyPosition.z > pointerManager.maxHoverZ)
                return; // beyond the approach zone

            InApproachZone = true;
            PreviewIndex = best;
        }

#if UNITY_EDITOR
        void OnDrawGizmos()
        {
            if (!drawGizmos)
                return;
            int n = Mathf.Max(1, config.buttonCount);
            float lineZ = LineZ;
            var size = new Vector3(config.padWidthMeters, 0.02f, config.padDepthMeters);
            for (int i = 0; i < n; i++)
            {
                var center = new Vector3(PadCenterX(i), 0f, lineZ);
                bool occ = i < occupied.Length && occupied[i];
                bool arm = i < armed.Length && armed[i];
                Gizmos.color = occ ? Color.green : arm ? Color.white : Color.gray;
                Gizmos.DrawWireCube(center, size);
                if (i == PreviewIndex)
                {
                    Gizmos.color = Color.yellow;
                    Gizmos.DrawWireCube(center, size + new Vector3(0.06f, 0f, 0.06f));
                }
                if (i == NearestPadIndex)
                {
                    // Highlight fade contour: the approach highlight is 0 at this boundary and
                    // ramps to full preview alpha at the pad edge. True corners are rounded
                    // (distance to the RECTANGLE); the wire cube is a close, cheap stand-in.
                    Gizmos.color = new Color(1f, 0.9f, 0.2f, 0.5f);
                    float r2 = config.highlightRadiusMeters * 2f;
                    Gizmos.DrawWireCube(center, size + new Vector3(r2, 0f, r2));
                }
                // Back-out radius: leaving this circle (any direction) cancels an overlay /
                // early-advances an auto slide fired from this pad.
                UnityEditor.Handles.color = new Color(1f, 0.3f, 0.3f, occ ? 0.9f : 0.25f);
                UnityEditor.Handles.DrawWireDisc(center, Vector3.up, config.backoutRadiusMeters);
            }

            if (pointerManager == null)
                return;
            float xMin = Mathf.Min(PadCenterX(0), PadCenterX(n - 1)) - config.padWidthMeters;
            float xMax = Mathf.Max(PadCenterX(0), PadCenterX(n - 1)) + config.padWidthMeters;
            Gizmos.color = Color.red; // back-out line: stepping behind it cancels/backs out
            Gizmos.DrawLine(new Vector3(xMin, 0f, pointerManager.MaxBackoutZ), new Vector3(xMax, 0f, pointerManager.MaxBackoutZ));
            Gizmos.color = Color.cyan; // approach (hover) line
            Gizmos.DrawLine(new Vector3(xMin, 0f, pointerManager.maxHoverZ), new Vector3(xMax, 0f, pointerManager.maxHoverZ));
        }
#endif
    }
}
