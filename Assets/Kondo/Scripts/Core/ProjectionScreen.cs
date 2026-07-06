using UnityEngine;

namespace Kondo.Core
{
    /// <summary>
    /// Defines the physical projection rectangle on the wall (in room space) and maps
    /// aim rays to normalized screen UV, including the artistic gain/offset trims.
    /// Room space: origin on the floor below the sensor, +Y up, +Z into the room,
    /// so the wall plane sits at z = wallZOffsetMeters and aim rays travel toward -Z.
    /// </summary>
    public class ProjectionScreen : MonoBehaviour
    {
        [Header("References")]
        public SensorPoseCalibrator calibrator;

        [Header("Settings")]
        [Tooltip("Per-install venue measurements (screen geometry + aim trims). All tunables live on this shared asset.")]
        public VenueSettings venue;

        public float screenWidthMeters => venue != null ? venue.screenWidthMeters : 4f;
        public float screenHeightMeters => venue != null ? venue.screenHeightMeters : 2.25f;
        public float screenTopBelowSensorMeters => venue != null ? venue.screenTopBelowSensorMeters : 0.3f;
        public float screenLateralOffsetMeters => venue != null ? venue.screenLateralOffsetMeters : 0f;
        public float wallZOffsetMeters => venue != null ? venue.wallZOffsetMeters : -0.05f;
        public bool flipX => venue == null || venue.screenFlipX;
        public Vector2 aimGain => venue != null ? venue.aimGain : new Vector2(1.4f, 1.6f);
        public Vector2 aimOffset => venue != null ? venue.aimOffset : Vector2.zero;
        public float edgeMargin => venue != null ? venue.edgeMargin : 0.05f;
        public float minTowardWall => venue != null ? venue.minTowardWall : 0.05f;

        void Awake()
        {
            if (venue == null)
                Debug.LogWarning("[ProjectionScreen] No VenueSettings asset assigned — using built-in defaults.", this);
        }

        public float SensorHeight
        {
            get
            {
                if (calibrator == null)
                    return 3f;
                return calibrator.IsCalibrated ? calibrator.CurrentHeight : calibrator.mountHeightMeters;
            }
        }

        /// <summary>Center of the projected image in room space.</summary>
        public Vector3 ScreenCenter => new Vector3(
            screenLateralOffsetMeters,
            SensorHeight - screenTopBelowSensorMeters - screenHeightMeters * 0.5f,
            wallZOffsetMeters);

        /// <summary>
        /// Intersects a room-space ray with the projection plane. Returns false when the
        /// ray doesn't head toward the wall. uv is normalized over the screen rect with
        /// gain/offset trims applied and clamped to ±edgeMargin; onScreen reports whether
        /// the trimmed hit lies within the rect (± margin).
        /// </summary>
        public bool RaycastToUV(Ray roomRay, out Vector2 uv, out Vector3 roomHit, out bool onScreen)
        {
            uv = default;
            roomHit = default;
            onScreen = false;

            Vector3 d = roomRay.direction;
            if (d.z >= -minTowardWall)
                return false;

            float t = (wallZOffsetMeters - roomRay.origin.z) / d.z;
            if (t <= 0f)
                return false;

            roomHit = roomRay.origin + d * t;
            Vector3 c = ScreenCenter;
            float u = 0.5f + (roomHit.x - c.x) / Mathf.Max(screenWidthMeters, 1e-3f) * (flipX ? -1f : 1f);
            float v = 0.5f + (roomHit.y - c.y) / Mathf.Max(screenHeightMeters, 1e-3f);

            Vector2 half = new Vector2(0.5f, 0.5f);
            uv = half + Vector2.Scale(aimGain, new Vector2(u, v) - half + aimOffset);

            onScreen = uv.x >= -edgeMargin && uv.x <= 1f + edgeMargin
                    && uv.y >= -edgeMargin && uv.y <= 1f + edgeMargin;

            uv.x = Mathf.Clamp(uv.x, -edgeMargin, 1f + edgeMargin);
            uv.y = Mathf.Clamp(uv.y, -edgeMargin, 1f + edgeMargin);
            return true;
        }

        /// <summary>
        /// Orthographic projection of a room-space point onto the screen plane (its X,Y only,
        /// no aim gain/offset), as a normalized UV — i.e. where the point sits over the
        /// projected image when viewed head-on. Used for debug visualization (skeleton/box
        /// overlays), not for aim. UV may fall outside 0..1.
        /// </summary>
        public Vector2 RoomToScreenUV(Vector3 roomPoint)
        {
            Vector3 c = ScreenCenter;
            float u = 0.5f + (roomPoint.x - c.x) / Mathf.Max(screenWidthMeters, 1e-3f) * (flipX ? -1f : 1f);
            float v = 0.5f + (roomPoint.y - c.y) / Mathf.Max(screenHeightMeters, 1e-3f);
            return new Vector2(u, v);
        }
    }
}
