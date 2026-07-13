using UnityEditor;
using UnityEngine;
using Kondo.Slideshow;

namespace Kondo.EditorTools
{
    /// <summary>
    /// Scene-view widget for the hotspot's hover point (a draggable handle plus the
    /// hover-radius disc, writing back to the normalized <see cref="SlideHotspot.point"/>)
    /// and, when <see cref="SlideHotspot.overrideExtent"/> is on, two draggable vertical
    /// lines writing back the normalized horizontal hover extent.
    /// </summary>
    [CustomEditor(typeof(SlideHotspot))]
    [CanEditMultipleObjects]
    public class SlideHotspotEditor : Editor
    {
        void OnSceneGUI()
        {
            var hotspot = (SlideHotspot)target;
            RectTransform rect = hotspot.Rect;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners); // 0 BL, 1 TL, 2 TR, 3 BR

            Vector3 world = hotspot.PointWorld;
            float worldRadius = hotspot.Radius * hotspot.transform.lossyScale.x;

            Handles.color = Color.cyan;
            Handles.DrawWireDisc(world, Vector3.forward, worldRadius);

            EditorGUI.BeginChangeCheck();
            float handleSize = HandleUtility.GetHandleSize(world) * 0.08f;
            Vector3 moved = Handles.FreeMoveHandle(world, handleSize, Vector3.zero, Handles.SphereHandleCap);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(hotspot, "Move Hotspot Point");
                hotspot.point = new Vector2(
                    Mathf.Clamp01(Mathf.InverseLerp(corners[0].x, corners[3].x, moved.x)),
                    Mathf.Clamp01(Mathf.InverseLerp(corners[0].y, corners[1].y, moved.y)));
                if (hotspot.indicator != null)
                    Undo.RecordObject(hotspot.indicator.transform, "Move Hotspot Point");
                hotspot.PositionIndicator();
                EditorUtility.SetDirty(hotspot);
                PrefabUtility.RecordPrefabInstancePropertyModifications(hotspot);
            }

            DrawExtentHandles(hotspot);
        }

        /// <summary>
        /// The two vertical extent lines with draggable mid-height handles (authored extents
        /// only — the derived equal-column slot is display-only in the gizmo). Extents are
        /// normalized SCREEN X, so the write-back inverse-lerps over the slide root's rect,
        /// mirroring how <see cref="SlideHotspot.GetExtentWorldLines"/> places the lines.
        /// </summary>
        static void DrawExtentHandles(SlideHotspot hotspot)
        {
            if (!hotspot.overrideExtent)
                return;

            hotspot.GetExtentWorldLines(out Vector3 minBottom, out Vector3 minTop, out Vector3 maxBottom, out Vector3 maxTop);
            Slide slide = hotspot.GetComponentInParent<Slide>();
            RectTransform slideRect = slide != null ? (RectTransform)slide.transform : hotspot.Rect;
            var slideCorners = new Vector3[4];
            slideRect.GetWorldCorners(slideCorners); // 0 BL, 1 TL, 2 TR, 3 BR

            Handles.color = Color.cyan;
            DragExtentLine(hotspot, minBottom, minTop, slideCorners, min: true);
            DragExtentLine(hotspot, maxBottom, maxTop, slideCorners, min: false);
        }

        static void DragExtentLine(SlideHotspot hotspot, Vector3 bottom, Vector3 top, Vector3[] slideCorners, bool min)
        {
            Handles.DrawLine(bottom, top);
            Vector3 mid = (bottom + top) * 0.5f;
            EditorGUI.BeginChangeCheck();
            float handleSize = HandleUtility.GetHandleSize(mid) * 0.08f;
            Vector3 moved = Handles.Slider(mid, Vector3.right, handleSize, Handles.SphereHandleCap, snap: 0f);
            if (!EditorGUI.EndChangeCheck())
                return;
            Undo.RecordObject(hotspot, "Move Hotspot Extent");
            float x01 = Mathf.Clamp01(Mathf.InverseLerp(slideCorners[0].x, slideCorners[3].x, moved.x));
            if (min)
                hotspot.extentMinOverride = x01;
            else
                hotspot.extentMaxOverride = x01;
            EditorUtility.SetDirty(hotspot);
            PrefabUtility.RecordPrefabInstancePropertyModifications(hotspot);
        }
    }
}
