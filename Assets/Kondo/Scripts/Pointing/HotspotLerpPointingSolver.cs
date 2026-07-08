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
    /// the <see cref="HotspotLerpConfig"/> curve blends the horizontal back toward the raw spine
    /// u with distance from the center. No points on the frame (no slide, zero interactable
    /// hotspots, stale push) means plain SpineHorizontal behavior.
    /// </summary>
    public class HotspotLerpPointingSolver : IPointingSolver
    {
        readonly SpinePointingSolver spine;
        readonly HotspotLerpConfig config;

        public bool HasBody => spine.HasBody;
        public Vector3 BodyPosition => spine.BodyPosition;

        public HotspotLerpPointingSolver(JointFilterConfig jointFilter, HorizontalPointingConfig horizontal,
                                         HotspotLerpConfig config)
        {
            spine = new SpinePointingSolver(jointFilter, horizontal);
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

            sample.ScreenUV = new Vector2(Mathf.Lerp(u, p.x, w), Mathf.Clamp01(p.y));
            return sample;
        }
    }
}
