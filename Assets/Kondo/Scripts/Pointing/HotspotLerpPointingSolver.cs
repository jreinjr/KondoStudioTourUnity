using System.Collections.Generic;
using UnityEngine;

namespace Kondo.Pointing
{
    /// <summary>
    /// Horizontal-only pointing that glides hotspot-to-hotspot: composes a
    /// <see cref="SpinePointingSolver"/> for the body reference and the spine screen fraction u
    /// (flipX, venue edges, depth-line fallback all included), then remaps the cursor onto the
    /// current slide's hotspot hover points carried on the frame (screen UV, in slide-hierarchy
    /// order — the same index space as the slideshow's hit-test columns and bottom-row slots —
    /// pushed by the slideshow layer). With n points, zone centers sit at (i+0.5)/n, and the
    /// polyline connecting the hover points, stretched over those centers, is the horizontal
    /// baseline: at a center the cursor sits exactly on that hotspot's point, at a zone edge on
    /// the midpoint between adjacent points. The <see cref="HotspotLerpConfig"/> horizontal curve
    /// (X: 1 = zone center, 0 = zone edges) pulls that baseline toward the NEAREST zone's point —
    /// 0 rides the polyline, 1 snaps hotspot-to-hotspot at zone edges — so the raw spine u only
    /// ever picks the position along the polyline, never the displayed X directly. The vertical
    /// rises from the horizontal-pointing
    /// hover line onto the polyline connecting the hover points — evaluated at the cursor's
    /// displayed X, holding the end heights flat outward from the first/last point — as the
    /// user's depth closes from the Hover line to the Select line, shaped by the vertical curve; with
    /// <see cref="HotspotLerpConfig.verticallyUncappedInactiveCursors"/> on, inactive users keep
    /// the spine's hover→select rise instead. No points on the frame (no slide, zero
    /// interactable hotspots, stale push) means plain SpineHorizontal behavior.
    /// </summary>
    public class HotspotLerpPointingSolver : IPointingSolver
    {
        readonly SpinePointingSolver spine;
        readonly HorizontalPointingConfig horizontal;
        readonly HotspotLerpConfig config;

        public bool HasBody => spine.HasBody;
        public Vector3 BodyPosition => spine.BodyPosition;

        public HotspotLerpPointingSolver(JointFilterConfig jointFilter, HorizontalPointingConfig horizontal,
                                         HotspotLerpConfig config)
        {
            spine = new SpinePointingSolver(jointFilter, horizontal);
            this.horizontal = horizontal;
            this.config = config;
        }

        public AimSample Update(in PointingFrame frame)
        {
            AimSample sample = spine.Update(frame);
            IReadOnlyList<Vector2> points = frame.HotspotPointsUv;
            if (!sample.HasScreenUV || points == null || points.Count == 0)
                return sample;

            int n = points.Count;
            // Raw spine fraction. The sample's AimU01 carries this same u out to the slideshow's
            // extent hit-test, so the remap below must only ever touch ScreenUV.
            float u = sample.ScreenUV.x;

            // Zone centers: the effective-extent centers carried on the frame (matching the
            // hit-test's hover extents), else the classic equal columns c_i = (i + 0.5) / n.
            IReadOnlyList<float> centers =
                frame.HotspotZoneCentersU != null && frame.HotspotZoneCentersU.Count == n
                    ? frame.HotspotZoneCentersU
                    : null;
            float Center(int idx) => centers != null ? centers[idx] : (idx + 0.5f) / n;

            // Baseline: the lerped hover point over the zone centers; u past the end centers
            // pins to the end hotspots (InverseLerp clamps).
            Vector2 p;
            int k; // nearest zone center to u: the snap target and the influence distance below
            if (n == 1)
            {
                p = points[0];
                k = 0;
            }
            else
            {
                // Smallest segment [c_i, c_i+1] containing u (linear scan; n is tiny). Assumes
                // centers are left-to-right — the slideshow warns per slide when they are not.
                int i = 0;
                while (i < n - 2 && u >= Center(i + 1))
                    i++;
                float t = Mathf.InverseLerp(Center(i), Center(i + 1), u);
                p = Vector2.Lerp(points[i], points[i + 1], t);
                k = t < 0.5f ? i : i + 1;
            }

            // Horizontal influence: 0 distance at the nearest zone center, 1 half a zone away —
            // the midpoint gap to the adjacent center on u's side (edge zones use their single
            // neighbor gap), which for equal columns is the old 1/(2n) everywhere.
            float halfGap;
            if (n == 1)
                halfGap = 0.5f;
            else if (k == 0)
                halfGap = (Center(1) - Center(0)) * 0.5f;
            else if (k == n - 1)
                halfGap = (Center(n - 1) - Center(n - 2)) * 0.5f;
            else
                halfGap = (u >= Center(k) ? Center(k + 1) - Center(k) : Center(k) - Center(k - 1)) * 0.5f;
            float d01 = Mathf.Clamp01(Mathf.Abs(u - Center(k)) / Mathf.Max(halfGap, 1e-4f));
            // Curve X axis is proximity to the zone center (1 there, 0 at the zone edges),
            // mirrored around each center.
            float w = Mathf.Clamp01(config.horizontalInfluence.Evaluate(1f - d01));

            // Final displayed X: the polyline baseline pulled toward the nearest zone's hover
            // point by the horizontal curve — 0 rides the polyline, 1 snaps hotspot-to-hotspot.
            float x = Mathf.Lerp(p.x, points[k].x, w);

            // Vertical target: the polyline connecting the hover points, evaluated at the
            // DISPLAYED x — not at u over the zone centers, where points authored away from
            // their centers warp height-vs-x near zone boundaries and read as a vertical jump
            // when crossing zones. InverseLerp clamps, so x outside the end points holds the
            // end heights (flat out to the screen edges). Duplicate-x points with different y
            // form a vertical segment and step here; truly shared points (same x and y) stay
            // continuous.
            float lineY;
            if (n == 1)
                lineY = points[0].y;
            else
            {
                int j = 0;
                while (j < n - 2 && x >= points[j + 1].x)
                    j++;
                lineY = Mathf.Lerp(points[j].y, points[j + 1].y,
                                   Mathf.InverseLerp(points[j].x, points[j + 1].x, x));
            }
            // Fixed drop below the hotspot line (screen pixels → UV; negative rides above).
            lineY -= config.verticalOffsetPixels / Mathf.Max(Screen.height, 1);

            // Vertical influence: rise from the horizontal-pointing hover line onto the hotspot
            // line as the user's depth closes from the Hover line (0) to the Select line (1).
            // Wall is at negative Z, so closer means smaller Z. With uncapped inactive cursors
            // on, a non-active user keeps the spine sample's vertical instead (the plain
            // SpineHorizontal hover→select rise) — only the active cursor rises onto the hotspot line.
            float zSpan = frame.HoverZ - frame.SelectZ;
            float depth01 = Mathf.Abs(zSpan) < 1e-4f
                ? 1f
                : Mathf.Clamp01((frame.HoverZ - spine.BodyPosition.z) / zSpan);
            float vw = Mathf.Clamp01(config.verticalInfluence.Evaluate(depth01));
            float v = config.verticallyUncappedInactiveCursors && !frame.IsActiveUser
                ? sample.ScreenUV.y
                : Mathf.Lerp(horizontal.hoverLineV01, lineY, vw);

            sample.ScreenUV = new Vector2(x, Mathf.Clamp01(v));
            return sample;
        }
    }
}
