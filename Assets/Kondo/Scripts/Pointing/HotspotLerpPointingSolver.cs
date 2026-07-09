using System.Collections.Generic;
using UnityEngine;

namespace Kondo.Pointing
{
    /// <summary>
    /// Horizontal-only pointing that glides hotspot-to-hotspot: composes a
    /// <see cref="SpinePointingSolver"/> for the body reference and the spine screen fraction u
    /// (flipX, venue edges, depth-line fallback all included), then remaps the cursor onto the
    /// current slide's hotspot hover points carried on the frame (screen UV, X-sorted, pushed by
    /// the slideshow layer). With n points, zone centers sit at (i+0.5)/n: at a center the cursor
    /// is exactly on that hotspot's point; between centers it lerps between adjacent points, and
    /// the <see cref="HotspotLerpConfig"/> horizontal curve blends the horizontal back toward the
    /// raw spine u with distance from the center. The vertical rises from the horizontal-pointing
    /// hover line onto the lerped hover-point line as the user's depth closes from the Hover line
    /// to the Select line, shaped by the vertical curve; with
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
            float u = sample.ScreenUV.x;

            // Lerped hover point over zone centers c_i = (i + 0.5) / n; u past the end
            // centers pins to the end hotspots (InverseLerp clamps).
            Vector2 p;
            if (n == 1)
            {
                p = points[0];
            }
            else
            {
                int i = Mathf.Clamp(Mathf.FloorToInt(u * n - 0.5f), 0, n - 2);
                float t = Mathf.InverseLerp((i + 0.5f) / n, (i + 1.5f) / n, u);
                p = Vector2.Lerp(points[i], points[i + 1], t);
            }

            // Horizontal influence: 0 distance at the nearest zone center, 1 at the midpoints
            // between zones and at the screen edges (both half a zone from a center).
            int k = Mathf.Clamp(Mathf.RoundToInt(u * n - 0.5f), 0, n - 1);
            float d01 = Mathf.Clamp01(Mathf.Abs(u - (k + 0.5f) / n) * (2f * n));
            float w = Mathf.Clamp01(config.horizontalInfluence.Evaluate(d01));

            // Vertical influence: rise from the horizontal-pointing hover line onto the lerped
            // hover-point line as the user's depth closes from the Hover line (0) to the Select
            // line (1). Wall is at negative Z, so closer means smaller Z. With uncapped inactive
            // cursors on, a non-active user keeps the spine sample's vertical instead (the plain
            // SpineHorizontal hover→select rise) — only the active cursor rises onto the hotspot line.
            float zSpan = frame.HoverZ - frame.SelectZ;
            float depth01 = Mathf.Abs(zSpan) < 1e-4f
                ? 1f
                : Mathf.Clamp01((frame.HoverZ - spine.BodyPosition.z) / zSpan);
            float vw = Mathf.Clamp01(config.verticalInfluence.Evaluate(depth01));
            float v = config.verticallyUncappedInactiveCursors && !frame.IsActiveUser
                ? sample.ScreenUV.y
                : Mathf.Lerp(horizontal.hoverLineV01, p.y, vw);

            sample.ScreenUV = new Vector2(Mathf.Lerp(u, p.x, w), Mathf.Clamp01(v));
            return sample;
        }
    }
}
