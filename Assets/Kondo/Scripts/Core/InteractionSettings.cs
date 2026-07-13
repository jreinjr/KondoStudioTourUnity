using UnityEngine;
using Kondo.Pointing;
using Kondo.Slideshow;

namespace Kondo.Core
{
    /// <summary>
    /// Project-wide interaction behavior: pointing/input modes, solver tuning, depth zones,
    /// active-user selection, cursor lifecycle, floor buttons, recording, debug toggles, and
    /// the slideshow's interaction switches. The pointing/slideshow components hold a
    /// reference to one of these and read it live through forwarding properties, so edits
    /// apply immediately (including in Play mode). Make alternate presets (mouse-override
    /// debug, recording playback, …) by DUPLICATING DefaultInteractionSettings — venue
    /// measurements live on <see cref="VenueSettings"/>, so presets never fork them.
    /// (Deliberately references Kondo.Pointing / Kondo.Slideshow types: this is the
    /// cross-cutting settings aggregate; everything compiles into Assembly-CSharp.)
    /// </summary>
    [CreateAssetMenu(fileName = "InteractionSettings", menuName = "Kondo/Interaction Settings")]
    public class InteractionSettings : ScriptableObject
    {
        [Header("Pointing Modes")]
        [Tooltip("Which cursor visual drives all users: the classic ring/dot, the animated variant cursor, Simple — one plain palette-tinted dot per user (dimmer/smaller inactive, brighter/larger active) — or Animated Simple — the active user gets a scaled-down beckon-forward/backup variant cursor (hotspot kinds ignored), everyone else a Simple-style palette dot. Switchable live in Play mode (cursors rebuild).")]
        public PointerCursorMode cursorMode = PointerCursorMode.Classic;

        [Tooltip("Which pointing implementation drives the cursor. Switchable live in Play mode.")]
        public PointingMode pointingMode = PointingMode.ArmRay;

        [Tooltip("Where skeletons come from: the live Nuitrack sensor, or a NuitrackRecordingPlayer replaying a recorded session. Orthogonal to the pointing mode; the mouse-override modes ignore it. Switchable live in Play mode.")]
        public NuitrackInputSource inputSource = NuitrackInputSource.LiveSensor;

        [Tooltip("How the single active (slideshow-driving) user is chosen. Switchable live in Play mode.")]
        public ActiveUserMode activeUserMode = ActiveUserMode.CentralPointing;

        [Header("Pointing Configs")]
        [Tooltip("Mapping + smoothing for the horizontal-only pointing modes (JointBoundsCenter, SpineHorizontal). The room-X edge calibration lives on the VenueSettings asset.")]
        public HorizontalPointingConfig horizontalPointing = new HorizontalPointingConfig();

        [Tooltip("Interaction box for the BoxCursor pointing mode (also visualized by the skeleton debug overlay).")]
        public BoxCursorConfig boxCursor = new BoxCursorConfig();

        [Tooltip("Hotspot-to-hotspot cursor gliding for the SpineHotspotLerp pointing mode (the spine mapping itself uses Horizontal Pointing above).")]
        public HotspotLerpConfig hotspotLerp = new HotspotLerpConfig();

        [Tooltip("Per-joint confidence gating, extrapolation, and One Euro smoothing.")]
        public JointFilterConfig jointFilter = new JointFilterConfig();

        [Tooltip("Aim-ray model selection and arm-switching hysteresis (ArmRay mode).")]
        public RayModelConfig rayModel = new RayModelConfig();

        [Tooltip("Enter/exit conditions for counting a user as pointing (ArmRay mode).")]
        public PointingDetectionConfig pointingDetection = new PointingDetectionConfig();

        [Tooltip("Cursor smoothing: screen-space One Euro, runs at sensor cadence.")]
        public OneEuroParams cursorFilter = new OneEuroParams(0.3f, 0.4f, 0.6f);

        [Tooltip("Cursor outlier rejection (runs before smoothing).")]
        public UvOutlierGateConfig outlierGate = new UvOutlierGateConfig();

        [Tooltip("Cursor spring & rest stabilizer (runs at render rate).")]
        public CursorStabilizerConfig cursorStabilizer = new CursorStabilizerConfig();

        [Header("Depth Zones & Active User Selection")]
        [Tooltip("ClosestToScreen: a challenger must stand at least this much closer to the wall (meters) than the active user to steal.")]
        [Min(0f)] public float closestDepthStealMarginMeters = 0.25f;

        [Tooltip("ClosestToScreen: minimum seconds the active user keeps status before a closer challenger can steal.")]
        [Min(0f)] public float closestMinHoldSeconds = 1f;

        [Tooltip("Depth zones: a user must be at room-space Z <= this (closer to the wall; wall is at negative Z) for the Hover zone. Used by the slideshow hover/select gating and the CentralClosestZone selector.")]
        public float maxHoverZ = 2.5f;

        [Tooltip("Depth zones: a user must be at room-space Z <= this (closer than MaxHoverZ) for the Select zone. Also centers the floor-button row when the FloorButtonTracker follows the Select line.")]
        public float maxSelectZ = 1.5f;

        [Tooltip("Remaps the 0..1 approach fraction (0 at the Max Hover Z line, 1 at the Max Select Z line) before it drives the cursor / hotspot-icon fills. Linear leaves the fill unchanged.")]
        public AnimationCurve depthProximityCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Tooltip("Depth zones: back-out line. While an overlay is open or an auto-advancing slide is holding, the active user stepping back past this Z (farther from the wall) backs out of it. Leave the override off to sit halfway between the Select and Hover lines; enable it to set an explicit distance.")]
        public bool overrideBackoutZ = false;
        public float maxBackoutZOverride = 2.0f;

        [Tooltip("FirstSeenInHover: depth hysteresis (meters). The active holder keeps the cursor until they step past MaxHoverZ + this margin, even though acquisition still requires being within MaxHoverZ. Prevents boundary flicker from sensor jitter.")]
        [Min(0f)] public float hoverExitMarginMeters = 0.2f;

        [Tooltip("A challenger must stand this much closer to the screen's center axis (meters) to steal active status from a pointing user.")]
        [Min(0f)] public float stealMarginMeters = 0.3f;

        [Tooltip("Minimum seconds a user keeps active status before anyone may steal it (while they keep pointing).")]
        [Min(0f)] public float minHoldSeconds = 1.5f;

        [Tooltip("Seconds the active user keeps status after they stop pointing, before handoff.")]
        [Min(0f)] public float activeLossGraceSeconds = 0.7f;

        [Tooltip("A user must have been pointing at least this long to become a candidate for active status.")]
        [Min(0f)] public float candidateMinPointSeconds = 0.3f;

        [Tooltip("Seconds after a skeleton disappears before its pointer state and cursor are removed.")]
        [Min(0f)] public float userLostGraceSeconds = 1f;

        [Header("Cursor Lifecycle & Appearance")]
        [Tooltip("Show cursors for non-active users (the active cursor is always shown).")]
        public bool showInactiveCursors = true;

        [Tooltip("Only show an inactive cursor while its user actually counts as pointing (hides incidental wall hits from arms in transit).")]
        public bool inactiveRequiresPointing = false;

        [Tooltip("Seconds the cursor holds its last position after aim is lost, before fading out.")]
        [Min(0f)] public float cursorHoldSeconds = 0.4f;

        [Min(0.01f)] public float cursorFadeInSeconds = 0.15f;
        [Min(0.01f)] public float cursorFadeOutSeconds = 0.5f;

        [Tooltip("Per-user identity colors, applied as a tint to inactive cursors (indexed by user ID).")]
        public Color[] userPalette =
        {
            new Color(0.25f, 0.8f, 1f),
            new Color(1f, 0.4f, 0.75f),
            new Color(0.6f, 1f, 0.35f),
            new Color(1f, 0.8f, 0.25f),
            new Color(0.7f, 0.55f, 1f),
            new Color(1f, 0.55f, 0.3f),
        };

        [Header("Floor Buttons")]
        [Tooltip("Geometry of the virtual floor-button pads (FloorButtons interaction model).")]
        public FloorButtonConfig floorButtons = new FloorButtonConfig();

        [Tooltip("Draw the pads and threshold lines in the Scene view (green = occupied, white = armed, gray = disarmed, yellow = preview).")]
        public bool drawFloorButtonGizmos = true;

        [Header("Nuitrack Recording (record)")]
        [Tooltip("Start a Nuitrack recording as soon as the scene starts.")]
        public bool nuitrackRecordOnStart = false;

        [Tooltip("Toggle Nuitrack recording with F3 at runtime.")]
        public bool nuitrackRecordHotkeyEnabled = true;

        [Min(0.1f)] public float nuitrackRecordFlushIntervalSeconds = 1f;

        [Header("Nuitrack Recording (playback)")]
        [Tooltip("Recording to play: an absolute path, or a filename/relative path resolved against persistentDataPath/NuitrackRecordings.")]
        public string recordingFilePath;

        [Tooltip("Load and play the recording as soon as the scene starts.")]
        public bool recordingPlayOnStart = false;

        [Tooltip("Restart from the beginning when the recording ends (otherwise playback stops and the users leave).")]
        public bool recordingLoop = false;

        [Header("Debug Visualizer")]
        public bool drawSensorPose = true;
        public bool drawScreenRect = true;
        public bool drawFloorGrid = true;
        public bool drawSkeletons = true;
        public bool drawRays = true;

        [Tooltip("Whether the runtime stats overlay starts visible (F1 toggles it at runtime without touching this asset).")]
        public bool showStatsOverlay = true;
        [Tooltip("Toggle the overlay with F1 at runtime.")]
        public bool statsHotkeyEnabled = true;

        [Header("Aim CSV Recorder")]
        [Tooltip("Start an aim CSV recording as soon as the scene starts.")]
        public bool aimCsvRecordOnStart = false;

        [Tooltip("Toggle aim CSV recording with F2 at runtime.")]
        public bool aimCsvHotkeyEnabled = true;

        [Min(0.1f)] public float aimCsvFlushIntervalSeconds = 1f;

        [Header("Slideshow Interaction")]
        [Tooltip("DepthZones: the original hover/select threshold lines. FloorButtons: bounded floor pads mapped by index to the slide's hotspots (requires the FloorButtonTracker). Switchable live in Play mode.")]
        public InteractionModel interactionModel = InteractionModel.DepthZones;

        [Tooltip("How hotspots are selected. Switchable live in Play mode.")]
        public HotspotSelectionMode hotspotMode = HotspotSelectionMode.InImage;

        [Tooltip("Horizontal-only pointing: honor each hotspot's authored Override Extent (its two " +
                 "vertical hover lines) as its floor-zone edges instead of the derived ones " +
                 "(midpoints to the neighboring zone centers, screen edges outermost). Zones stay " +
                 "centered on the authored hover points either way — that center is the cursor's " +
                 "snap peak — and hotspots without an authored extent keep the derived edges, so " +
                 "mixed slides stay coherent. The zones drive both the hover hit-test and the " +
                 "SpineHotspotLerp cursor's snap. Switchable live in Play mode.")]
        public bool useHotspotExtents = false;

        [Tooltip("Wake when any tracked body is within the depth Hover zone (z <= maxHoverZ). Scans ALL tracked bodies, not just the active user — a non-pointing visitor never becomes active under the pointing selectors.")]
        public bool wakeOnHoverZone = true;

        [Tooltip("Wake when any tracked body is within the Select zone (z <= maxSelectZ).")]
        public bool wakeOnSelectZone = true;

        [Tooltip("Wake when a floor pad is occupied (includes the digit-key dev simulation).")]
        public bool wakeOnButtonPress = true;

        [Tooltip("Wake when a body is approaching the floor pads (laterally aligned within the Hover zone).")]
        public bool wakeOnButtonHover = true;
    }
}
