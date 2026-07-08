using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kondo.Slideshow
{
    /// <summary>
    /// Floor-plan graphic highlighting the room the current slide belongs to: a static
    /// floorplan image with one exactly-overlaid fill sprite per <see cref="SlideRoom"/>,
    /// the active room's fill at <see cref="SlideshowStyle.minimapFillOpacity"/>, the rest
    /// at 0. The <see cref="SlideshowController"/> owns room and visibility (updated only
    /// when a slide settles into Idle, so same-room transitions show no change; hidden
    /// while asleep, during overlays, and on slides tagged <see cref="SlideRoom.None"/>).
    /// All fades ease toward their targets in Update, mirroring
    /// <see cref="SlideshowHelperText"/> — deliberately not <see cref="Fading.Fade"/>.
    /// </summary>
    public class MinimapView : MonoBehaviour
    {
        [Serializable]
        public class RoomFill
        {
            public SlideRoom room;
            public CanvasGroup group;
        }

        public SlideshowStyle style;
        [Tooltip("Drives the whole-minimap (floorplan + fills) show/hide fade.")]
        public CanvasGroup rootGroup;
        public List<RoomFill> fills = new List<RoomFill>();

        SlideRoom currentRoom = SlideRoom.None;
        bool visible;

        void Awake()
        {
            // Start fully hidden; the first EnterIdle fades the minimap in, so nothing
            // flashes over the boot reveal.
            if (rootGroup != null)
                rootGroup.alpha = 0f;
            foreach (RoomFill fill in fills)
                if (fill.group != null)
                    fill.group.alpha = 0f;
        }

        void Update()
        {
            float fade = style != null ? style.minimapFadeSeconds : 0.4f;
            float step = Time.deltaTime / Mathf.Max(fade, 1e-3f);
            float opacity = style != null ? style.minimapFillOpacity : 0.6f;
            if (rootGroup != null)
            {
                float rootTarget = visible && currentRoom != SlideRoom.None ? 1f : 0f;
                if (!Mathf.Approximately(rootGroup.alpha, rootTarget))
                    rootGroup.alpha = Mathf.MoveTowards(rootGroup.alpha, rootTarget, step);
            }
            foreach (RoomFill fill in fills)
            {
                if (fill.group == null)
                    continue;
                float target = fill.room == currentRoom ? opacity : 0f;
                if (!Mathf.Approximately(fill.group.alpha, target))
                    fill.group.alpha = Mathf.MoveTowards(fill.group.alpha, target, step);
            }
        }

        /// <summary>None keeps the last fill lit so the whole-minimap fade-out reads right.</summary>
        public void ShowRoom(SlideRoom room)
        {
            if (room != SlideRoom.None)
                currentRoom = room;
        }

        public void SetVisible(bool value) => visible = value;
    }
}
