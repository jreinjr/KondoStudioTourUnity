using UnityEngine;

namespace Kondo.Core
{
    /// <summary>
    /// Physical facts about the installation, measured on site and re-measured whenever the
    /// hardware moves: the sensor's mounting pose, the projected screen's geometry and aim
    /// trims, and the room-X ↔ screen-X mapping shared by the horizontal pointing modes and
    /// the floor buttons. One asset per install (DefaultVenueSettings) — behavior presets
    /// live on <see cref="InteractionSettings"/> instead, so alternate presets never
    /// duplicate these measurements. Components read this live through forwarding
    /// properties, so edits apply immediately (including in Play mode).
    /// </summary>
    [CreateAssetMenu(fileName = "VenueSettings", menuName = "Kondo/Venue Settings")]
    public class VenueSettings : ScriptableObject
    {
        [Header("Sensor Manual Pose (used when Override Pose is on, or as a fallback)")]
        [Tooltip("Ignore the floor plane and use the manual values below. Use when the floor estimate is unavailable or untrusted.")]
        public bool overridePose = false;

        [Tooltip("Sensor lens height above the floor, meters (10 ft ≈ 3.05).")]
        [Min(0.2f)] public float mountHeightMeters = 3.05f;

        [Tooltip("Downward tilt of the sensor from horizontal, degrees.")]
        [Range(0f, 89f)] public float tiltDownDegrees = 30f;

        [Tooltip("Roll of the sensor around its view axis, degrees.")]
        [Range(-45f, 45f)] public float rollDegrees = 0f;

        [Header("Floor Auto-Calibration")]
        [Tooltip("Seconds of floor samples to collect before freezing the pose.")]
        [Min(0.5f)] public float warmupSeconds = 3f;

        [Tooltip("If no usable pose exists after this long, fall back to the manual values (a warning shows in the debug overlay).")]
        [Min(1f)] public float floorTimeoutSeconds = 10f;

        [Tooltip("Reject floor samples whose height differs from the running median by more than this (meters).")]
        [Min(0.01f)] public float outlierHeightMeters = 0.3f;

        [Tooltip("Reject floor samples whose normal differs from the running mean by more than this (degrees).")]
        [Min(0.1f)] public float outlierAngleDegrees = 5f;

        [Tooltip("Minimum accepted samples required before the pose snapshot is taken.")]
        [Min(1)] public int minSamples = 20;

        [Header("Physical Screen (meters, measured on site)")]
        [Tooltip("Width of the projected image.")]
        [Min(0.1f)] public float screenWidthMeters = 4f;

        [Tooltip("Height of the projected image.")]
        [Min(0.1f)] public float screenHeightMeters = 2.25f;

        [Tooltip("Vertical distance from the sensor lens down to the TOP edge of the projected image.")]
        public float screenTopBelowSensorMeters = 0.3f;

        [Tooltip("Horizontal offset of the screen center relative to the sensor (positive = +X in room space). 0 when the sensor is centered above the image.")]
        public float screenLateralOffsetMeters = 0f;

        [Tooltip("Z of the wall/projection plane in room space. Negative = the wall surface is slightly behind the sensor lens.")]
        public float wallZOffsetMeters = -0.05f;

        [Header("Aim Trims (artistic control)")]
        [Tooltip("Mirror the horizontal axis. Flip this if pointing left moves the cursor right.")]
        public bool screenFlipX = true;

        [Tooltip("Aim amplification around the screen center. >1 lets users reach the edges without fully extending their arm. Vertical range is usually smaller, so Y gain is typically higher.")]
        public Vector2 aimGain = new Vector2(1.4f, 1.6f);

        [Tooltip("Aim bias in normalized screen units, applied before gain (e.g. raise Y if everyone systematically aims low).")]
        public Vector2 aimOffset = Vector2.zero;

        [Tooltip("How far past the screen edge (normalized) a hit may land and still count as on-screen; the cursor 'pins' to the edge instead of vanishing.")]
        [Range(0f, 0.5f)] public float edgeMargin = 0.05f;

        [Tooltip("Minimum component of the aim direction toward the wall; rays flatter than this produce no hit.")]
        [Range(0.01f, 0.5f)] public float minTowardWall = 0.05f;

        [Header("Room X Mapping (horizontal pointing & floor buttons)")]
        [Tooltip("Room-space X (meters) that maps to the left screen edge (U=0) before flip.")]
        public float roomXAtLeftEdgeMeters = -1.5f;

        [Tooltip("Room-space X (meters) that maps to the right screen edge (U=1) before flip.")]
        public float roomXAtRightEdgeMeters = 1.5f;
    }
}
