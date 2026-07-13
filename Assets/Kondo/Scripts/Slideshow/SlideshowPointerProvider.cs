using System.Collections.Generic;
using Kondo.Pointing;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kondo.Slideshow
{
    /// <summary>
    /// Unifies hover sources into screen-pixel points (bottom-left origin): the
    /// mouse, counted only while it has moved recently (kiosk mice park), and the
    /// active Nuitrack user's cursor UV. Hotspot hit-testing consumes ScreenPoints.
    /// </summary>
    public class SlideshowPointerProvider : MonoBehaviour
    {
        public SlideshowStyle style;
        public UserPointerManager pointerManager;

        readonly List<Vector2> points = new List<Vector2>();
        Vector2 lastMousePos;
        bool mouseBaselined;
        float lastMouseMoveTime = float.NegativeInfinity;

        public IReadOnlyList<Vector2> ScreenPoints => points;

        /// <summary>Index of the active Nuitrack user's entry in ScreenPoints, or -1 when absent.</summary>
        public int SkeletonPointIndex { get; private set; } = -1;

        /// <summary>
        /// Raw horizontal aim of the skeleton entry, in screen pixels (bottom-left origin): the
        /// active user's pre-remap <see cref="AimSample.AimU01"/>. The horizontal column hit-test
        /// keys off this instead of the drawn cursor (which the SpineHotspotLerp mode pins onto
        /// hover points, often outside their own column). NaN when absent — no skeleton entry, a
        /// non-horizontal mode, or the cursor-hold window after tracking loss.
        /// </summary>
        public float SkeletonAimX { get; private set; } = float.NaN;

        /// <summary>The mouse has moved within the style's active window (kiosk mice park, so this is dev-only in practice). The screensaver reads it as an engagement/wake signal.</summary>
        public bool MouseRecentlyActive => Time.time - lastMouseMoveTime < (style != null ? style.mouseActiveSeconds : 4f);

        void Update()
        {
            points.Clear();
            SkeletonPointIndex = -1;
            SkeletonAimX = float.NaN;

            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 pos = mouse.position.ReadValue();
                float threshold = style != null ? style.mouseMoveThresholdPixels : 2f;
                if (!mouseBaselined)
                {
                    // Startup snaps are not movement: the device state reads a zeroed (0,0) until
                    // the OS cursor syncs on focus, so ignore that placeholder and require a real
                    // position to hold still for one frame before deltas count as movement — a
                    // phantom "move" here would wake the screensaver at boot.
                    mouseBaselined = pos != Vector2.zero &&
                                     (pos - lastMousePos).sqrMagnitude <= threshold * threshold;
                    lastMousePos = pos;
                }
                else if ((pos - lastMousePos).sqrMagnitude > threshold * threshold)
                {
                    if (!MouseRecentlyActive)
                        Debug.Log($"[SlideshowPointerProvider] Mouse active: {lastMousePos} → {pos} t={Time.time:F2}");
                    lastMouseMoveTime = Time.time;
                    lastMousePos = pos;
                }
                float activeWindow = style != null ? style.mouseActiveSeconds : 4f;
                if (Time.time - lastMouseMoveTime < activeWindow)
                    points.Add(pos);
            }

            if (pointerManager != null && pointerManager.ActiveUserId >= 0 &&
                pointerManager.States.TryGetValue(pointerManager.ActiveUserId, out var state) &&
                state.HasUv && state.TimeSinceUV <= pointerManager.cursorHoldSeconds)
            {
                // Same mapping PointerCursorView uses: UV 0..1, bottom-left origin, full
                // screen. The point carries the spring-smoothed DisplayUv (2D-mode hit-testing
                // and the display-only magnet distance); SkeletonAimX carries the raw aim the
                // horizontal column hit-test consumes. (The magnet pull is excluded from both.)
                SkeletonPointIndex = points.Count;
                points.Add(new Vector2(
                    Mathf.Clamp01(state.DisplayUv.x) * Screen.width,
                    Mathf.Clamp01(state.DisplayUv.y) * Screen.height));
                SkeletonAimX = state.Sample.HasAimU01 ? state.Sample.AimU01 * Screen.width : float.NaN;
            }
        }
    }
}
