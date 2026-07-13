using System;
using System.Collections.Generic;
using UnityEngine;
using Kondo.Core;
using NuitrackSDK;

namespace Kondo.Pointing
{
    /// <summary>Which pointing implementation drives the cursor. Selected on <see cref="UserPointerManager"/>.</summary>
    public enum PointingMode
    {
        [Tooltip("Aim ray from the arm (forearm/whole-arm fallback chain). The original, full 2D pointing.")]
        ArmRay,
        [Tooltip("Horizontal-only: smoothed center of the bounding box of the user's joints (raising an arm biases it sideways).")]
        JointBoundsCenter,
        [Tooltip("Horizontal-only: lateral position of the torso/spine joint (where the user stands).")]
        SpineHorizontal,
        [Tooltip("A screen-aspect box centered on the user's torso; the hand inside it (the one nearer the screen) is the cursor, mapped by its position in the box.")]
        BoxCursor,
        [Tooltip("Development/override: the cursor follows the mouse exclusively, ignoring the skeleton and how close the user stands. Drives the show from the mouse.")]
        MouseOverride,
        [Tooltip("Development/override: mouse X drives the cursor X; mouse Y drives a virtual standing distance (Hover zone at 10% screen height, Select zone at 50%) instead of the cursor Y, so the depth-zone interaction can be tested from the mouse.")]
        MouseOverrideWithDistance,
        [Tooltip("Horizontal-only: like SpineHorizontal, but the cursor rides the polyline through the current slide's hotspot hover points (flat out to the screen edges past the outermost points), and each hotspot's floor zone — shared with the hover hit-test: centered on its hover point by default, or its authored extent when honored — pulls the cursor onto that hover point via the Hotspot Lerp curve as the user nears the zone center. Falls back to SpineHorizontal when the slide has no interactable hotspots.")]
        SpineHotspotLerp,
    }

    /// <summary>
    /// Where <see cref="UserPointerManager"/> gets its Nuitrack users: the live sensor or a
    /// <c>Kondo.Recording.NuitrackRecordingPlayer</c> replaying a recorded session. Orthogonal
    /// to <see cref="PointingMode"/> — a recording drives any skeleton solver (ArmRay,
    /// BoxCursor, …), and the mouse-override modes ignore the source exactly as they ignore
    /// the sensor.
    /// </summary>
    public enum NuitrackInputSource
    {
        [Tooltip("Skeletons come from the live Nuitrack sensor.")]
        LiveSensor,
        [Tooltip("Skeletons come from a NuitrackRecordingPlayer replaying a recorded session file.")]
        NuitrackRecording,
    }

    /// <summary>Per-frame inputs handed to every <see cref="IPointingSolver"/>.</summary>
    public readonly struct PointingFrame
    {
        public readonly UserData User;
        public readonly float Dt;
        public readonly Matrix4x4 RoomFromSensor;
        public readonly ProjectionScreen Screen;
        /// <summary>Room-space Z (meters) of the Hover-zone boundary (farther from the wall). The horizontal cursor sits on its hover line at or beyond this distance.</summary>
        public readonly float HoverZ;
        /// <summary>Room-space Z (meters) of the Select-zone boundary (closer to the wall). The horizontal cursor reaches its select line at or within this distance.</summary>
        public readonly float SelectZ;
        /// <summary>Room-space X (meters) mapping to the left screen edge (U=0) before flip. Venue calibration (see VenueSettings).</summary>
        public readonly float RoomXAtLeftEdge;
        /// <summary>Room-space X (meters) mapping to the right screen edge (U=1) before flip.</summary>
        public readonly float RoomXAtRightEdge;
        /// <summary>Hover points (screen UV) of the current slide's interactable hotspots, in
        /// slide-hierarchy order — index k is the same hotspot as the hit-test's column k and
        /// bottom-row slot k. Pushed by the slideshow layer each Idle frame; null when absent
        /// or stale. Consumed by <see cref="PointingMode.SpineHotspotLerp"/>.</summary>
        public readonly IReadOnlyList<Vector2> HotspotPointsUv;
        /// <summary>Effective floor zones (normalized screen X: x = min, y = center, z = max)
        /// paired 1:1 with <see cref="HotspotPointsUv"/> — the same zones the slideshow's
        /// horizontal hover hit-test uses. Centers sit at the authored hover points; edges at
        /// the midpoints between adjacent centers, or the authored extent lines when honored.
        /// The SpineHotspotLerp influence snaps toward a hotspot's hover point within its zone.
        /// Null (or count-mismatched) falls back to zones derived from the hover points
        /// themselves.</summary>
        public readonly IReadOnlyList<Vector3> HotspotZonesU;
        /// <summary>Whether this user is the manager's active user (as of the previous frame —
        /// solvers run before this frame's active-user selection). Consumed by
        /// <see cref="PointingMode.SpineHotspotLerp"/> for <see cref="HotspotLerpConfig.verticallyUncappedInactiveCursors"/>.</summary>
        public readonly bool IsActiveUser;

        public PointingFrame(UserData user, float dt, Matrix4x4 roomFromSensor, ProjectionScreen screen, float hoverZ, float selectZ,
                             float roomXAtLeftEdge, float roomXAtRightEdge, IReadOnlyList<Vector2> hotspotPointsUv = null,
                             bool isActiveUser = false, IReadOnlyList<Vector3> hotspotZonesU = null)
        {
            User = user;
            Dt = dt;
            RoomFromSensor = roomFromSensor;
            Screen = screen;
            HoverZ = hoverZ;
            SelectZ = selectZ;
            RoomXAtLeftEdge = roomXAtLeftEdge;
            RoomXAtRightEdge = roomXAtRightEdge;
            HotspotPointsUv = hotspotPointsUv;
            HotspotZonesU = hotspotZonesU;
            IsActiveUser = isActiveUser;
        }
    }

    /// <summary>
    /// A per-user pointing strategy: consumes one user's skeleton each frame and produces an
    /// <see cref="AimSample"/> (screen UV + IsPointing). One instance per user, created and
    /// driven by <see cref="UserPointerManager"/>. <see cref="BodyPosition"/> is the user's
    /// room-space body reference used by active-user selection (its X for centrality, its Z
    /// for distance to the screen).
    /// </summary>
    public interface IPointingSolver
    {
        AimSample Update(in PointingFrame frame);
        bool HasBody { get; }
        Vector3 BodyPosition { get; }
    }

    /// <summary>
    /// Maps a user's lateral room position to a horizontal cursor for the horizontal-only
    /// pointing modes (<see cref="PointingMode.JointBoundsCenter"/>, <see cref="PointingMode.SpineHorizontal"/>).
    /// These don't aim at the wall — they answer "where is the user standing", so the mapping
    /// is a simple room-X range to screen U. The cursor's vertical position rises with distance:
    /// it rides the <see cref="hoverLineV01"/> (low) when the user is far and rises toward the
    /// <see cref="selectLineV01"/> (slightly higher) as they approach the wall, so closing in
    /// nudges the cursor up. Requires on-site calibration.
    /// </summary>
    [Serializable]
    public class HorizontalPointingConfig
    {
        [Tooltip("Mirror the horizontal axis (match the projection's flip so moving right on the floor moves the cursor right on the wall).")]
        public bool flipX = true;

        [Tooltip("Vertical screen line (0 = bottom, 1 = top) the cursor rides when the user is far (at/beyond the Hover-zone distance). Near the bottom of the screen.")]
        [Range(0f, 1f)] public float hoverLineV01 = 0.03f;

        [Tooltip("Vertical screen line (0 = bottom, 1 = top) the cursor rises to when the user is close (at/within the Select-zone distance). Slightly higher than the hover line.")]
        [Range(0f, 1f)] public float selectLineV01 = 0.10f;

        [Tooltip("One Euro filter applied to the bounding-box extents (JointBoundsCenter only) so they survive joints popping in and out.")]
        public OneEuroParams extentFilter = new OneEuroParams(1.0f, 0.3f, 1.0f);

        /// <summary>
        /// Build the horizontal-only aim sample for a given room-space body position. Shared by
        /// the spine and joint-bounds solvers. U comes from the body's lateral X (mapped over the
        /// venue's room-X edge calibration, carried on the frame); V interpolates from
        /// <see cref="hoverLineV01"/> to <see cref="selectLineV01"/> as the body's Z closes
        /// from <paramref name="hoverZ"/> (far) to <paramref name="selectZ"/> (near), so the
        /// cursor rises as the user approaches. OnScreen reflects the mapped X range.
        /// </summary>
        public AimSample ToHorizontalSample(bool hasBody, Vector3 bodyRoom, float hoverZ, float selectZ,
                                            float roomXAtLeftEdgeMeters, float roomXAtRightEdgeMeters)
        {
            if (!hasBody)
                return new AimSample { HasRay = false, IsPointing = false, HasScreenUV = false };

            float span = roomXAtRightEdgeMeters - roomXAtLeftEdgeMeters;
            float t = Mathf.Abs(span) < 1e-4f ? 0.5f : (bodyRoom.x - roomXAtLeftEdgeMeters) / span;
            bool onScreen = t >= 0f && t <= 1f;
            float u = Mathf.Clamp01(t);
            if (flipX)
                u = 1f - u;

            // Rise from the hover line (at hoverZ, far) to the select line (at selectZ, near) as
            // the user closes in. Wall is at negative Z, so closer means smaller Z.
            float zSpan = hoverZ - selectZ;
            float rise = Mathf.Abs(zSpan) < 1e-4f ? 1f : Mathf.Clamp01((hoverZ - bodyRoom.z) / zSpan);
            float v = Mathf.Lerp(hoverLineV01, selectLineV01, rise);

            return new AimSample
            {
                HasRay = false,
                IsPointing = true,
                Quality = 1f,
                HasScreenUV = true,
                ScreenUV = new Vector2(u, Mathf.Clamp01(v)),
                OnScreen = onScreen,
                HasAimU01 = true,
                AimU01 = u, // raw aim; survives the SpineHotspotLerp remap of ScreenUV untouched
            };
        }
    }

    /// <summary>
    /// Config for <see cref="PointingMode.SpineHotspotLerp"/>: how strongly the nearest hover
    /// point pulls the cursor's horizontal position off the hover-point polyline, and how the
    /// vertical rises from the
    /// <see cref="HorizontalPointingConfig.hoverLineV01"/> onto the lerped hover-point line as
    /// the user approaches; the spine mapping itself comes from <see cref="HorizontalPointingConfig"/>.
    /// </summary>
    [Serializable]
    public class HotspotLerpConfig
    {
        [Tooltip("Snap-gravity of the cursor's HORIZONTAL position toward the nearest hotspot's hover point, vs proximity to that hotspot's floor-zone center. X axis: 1 = at the zone center, 0 = at/beyond the zone's edges (its extent lines). Y axis (clamped 0..1): 0 = ride the hover-point polyline at the raw spine position (flat out to the screen edges past the outermost points), 1 = X snaps to the nearest zone's hover point. Any value above 0 at X=0 steps sideways when the user crosses a zone edge: a constant 1 snaps hotspot-to-hotspot, while the default Linear(0,0 → 1,1) stays continuous and makes the cursor reach the hover point faster and linger there longer as the user nears the zone center.")]
        public AnimationCurve horizontalInfluence = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Tooltip("Hover-point influence on the cursor's VERTICAL position vs the user's depth. X axis: 0 = at the Hover line (max hover Z), 1 = at the Select line. Y axis (clamped 0..1): 0 = cursor rides the Horizontal Pointing hover line height, 1 = cursor sits on the line connecting the hotspot hover points (evaluated at the cursor's displayed X; flat outward from the first/last point). Default Linear(0,0 → 1,1): at the hover line the cursor rides low, rising onto the hotspot line as the user closes on the select line.")]
        public AnimationCurve verticalInfluence = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        [Tooltip("Fixed vertical offset of the line the cursor rides, in screen pixels BELOW the line connecting the hotspot hover points (negative rides above). The vertical influence rises the cursor onto this offset line; 0 rides the hover points exactly.")]
        public float verticalOffsetPixels = 50f;

        [Tooltip("When on, only the ACTIVE user's cursor rises onto the hotspot hover-point line; inactive cursors rise from the Horizontal Pointing hover line to its select line instead (the plain SpineHorizontal rise), over the same Hover→Select depth range.")]
        public bool verticallyUncappedInactiveCursors = false;
    }

    /// <summary>
    /// A screen-aspect-ratio box, parallel to the screen and centered on the user's body, that
    /// maps a hand's position within it to the full screen (used by <see cref="PointingMode.BoxCursor"/>).
    /// The box is centered horizontally on the spine and, by default, vertically on the
    /// spine–shoulder intersection (the shoulder midpoint), with an adjustable offset.
    /// </summary>
    [Serializable]
    public class BoxCursorConfig
    {
        [Tooltip("Width of the interaction box in meters. Its height follows the screen's aspect ratio. A hand inside the box becomes the cursor.")]
        [Min(0.05f)] public float boxWidthMeters = 0.9f;

        [Tooltip("Vertical offset (meters) of the box center from the spine–shoulder intersection (shoulder midpoint). Positive raises the box.")]
        public float verticalOffsetMeters = 0f;

        [Tooltip("Mirror the horizontal axis so the cursor moves the same way the projection does.")]
        public bool flipX = true;

        [Tooltip("Use the wrist joint instead of the hand joint as the cursor point (the hand joint tends to flip around the palm).")]
        public bool useWristForHand = false;

        /// <summary>
        /// Compute the box from body joints: centered horizontally on the torso (or shoulder
        /// midpoint), vertically on the shoulder midpoint plus <see cref="verticalOffsetMeters"/>,
        /// with the screen's aspect ratio. Returns false if no body reference is available.
        /// </summary>
        public bool TryComputeBox(bool hasTorso, Vector3 torso, bool hasLeftShoulder, Vector3 leftShoulder,
            bool hasRightShoulder, Vector3 rightShoulder, ProjectionScreen screen,
            out Vector3 center, out float width, out float height)
        {
            center = default;
            width = 0f;
            height = 0f;

            bool hasShoulders = hasLeftShoulder && hasRightShoulder;
            Vector3 shoulderMid = hasShoulders ? (leftShoulder + rightShoulder) * 0.5f : Vector3.zero;

            float cx;
            if (hasTorso) cx = torso.x;
            else if (hasShoulders) cx = shoulderMid.x;
            else return false;

            float baseY = hasShoulders ? shoulderMid.y : (hasTorso ? torso.y : 0f);
            float cz = hasTorso ? torso.z : (hasShoulders ? shoulderMid.z : 0f);
            center = new Vector3(cx, baseY + verticalOffsetMeters, cz);

            width = Mathf.Max(0.05f, boxWidthMeters);
            float aspect = screen != null
                ? screen.screenHeightMeters / Mathf.Max(screen.screenWidthMeters, 1e-3f)
                : 0.5625f;
            height = width * aspect;
            return true;
        }
    }
}
