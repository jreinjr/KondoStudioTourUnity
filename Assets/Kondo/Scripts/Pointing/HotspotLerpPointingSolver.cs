using System.Collections.Generic;
using UnityEngine;

namespace Kondo.Pointing
{
    /// <summary>
    /// Horizontal-only pointing that rides the hover-point polyline: composes a
    /// <see cref="SpinePointingSolver"/> for the body reference and the spine screen fraction u
    /// (flipX, venue edges, depth-line fallback all included), then snaps the cursor toward the
    /// current slide's hotspot hover points carried on the frame (screen UV, in slide-hierarchy
    /// order — the same index space as the slideshow's hit-test zones and bottom-row slots —
    /// pushed by the slideshow layer). The horizontal baseline is u itself, so the cursor traces
    /// the polyline through the hover points — flat out to the screen edges past the outermost
    /// points, exactly the line the Slide gizmo draws — via the vertical evaluation below. Each
    /// hotspot's floor zone (min/center/max, carried on the frame and shared with the hover
    /// hit-test: point-centered midpoint zones, or authored extents when honored) drives the
    /// <see cref="HotspotLerpConfig"/> horizontal curve (X: 1 = zone center, 0 = at/beyond the
    /// zone edges), which pulls the baseline toward that zone's hover point — 0 rides the
    /// polyline at the raw spine position, 1 snaps hotspot-to-hotspot within zones. The vertical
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
            // zone hit-test, so the remap below must only ever touch ScreenUV.
            float u = sample.ScreenUV.x;

            // Floor zones (x = min, y = center, z = max): the effective zones carried on the
            // frame (matching the hit-test's hover zones); when absent/stale, zones derived from
            // the hover points themselves (point-centered, midpoint boundaries, screen edges
            // outermost) — never even columns, so the glide always follows the authored points.
            IReadOnlyList<Vector3> zones =
                frame.HotspotZonesU != null && frame.HotspotZonesU.Count == n
                    ? frame.HotspotZonesU
                    : null;
            Vector3 Zone(int idx)
            {
                if (zones != null)
                    return zones[idx];
                float min = idx == 0 ? 0f : (points[idx - 1].x + points[idx].x) * 0.5f;
                float max = idx == n - 1 ? 1f : (points[idx].x + points[idx + 1].x) * 0.5f;
                return new Vector3(min, points[idx].x, max);
            }

            // Nearest zone k: the zone containing u with the nearest center (the hit-test's
            // overlap rule, minus its hover stickiness), else the nearest center outright
            // (authored extents may leave gaps — there the pull fades to zero anyway).
            int k = 0, kContained = -1;
            float bestContainedDist = float.MaxValue, bestCenterDist = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                Vector3 z = Zone(i);
                float d = Mathf.Abs(u - z.y);
                if (u >= z.x && u <= z.z && d < bestContainedDist)
                {
                    bestContainedDist = d;
                    kContained = i;
                }
                if (d < bestCenterDist)
                {
                    bestCenterDist = d;
                    k = i;
                }
            }
            if (kContained >= 0)
                k = kContained;

            // Horizontal influence: proximity to zone k's center, normalized per side to the
            // zone's own edges — 0 at the center, 1 at/beyond its extent lines.
            Vector3 zk = Zone(k);
            float side = u >= zk.y ? zk.z - zk.y : zk.y - zk.x;
            float d01 = Mathf.Clamp01(Mathf.Abs(u - zk.y) / Mathf.Max(side, 1e-4f));
            // Curve X axis is proximity to the zone center (1 there, 0 at the zone edges),
            // mirrored around each center.
            float w = Mathf.Clamp01(config.horizontalInfluence.Evaluate(1f - d01));

            // Final displayed X: the raw spine u — which rides the hover-point polyline via the
            // vertical evaluation below, flat out to the screen edges — pulled toward the nearest
            // zone's hover point by the horizontal curve.
            float x = Mathf.Lerp(u, points[k].x, w);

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
