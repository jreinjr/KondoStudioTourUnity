using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Kondo.Slideshow
{
    /// <summary>
    /// Floor-plan graphic highlighting the room the current slide belongs to: a static
    /// floorplan image with one exactly-overlaid fill sprite per <see cref="SlideRoom"/>,
    /// the active room's fill pulsing between <see cref="SlideshowStyle.minimapFillOpacityMin"/>
    /// and <see cref="SlideshowStyle.minimapFillOpacityMax"/>, the rest at 0. Each room can
    /// also carry a "you are here" graphic that sits at full alpha while its room is active
    /// (so it fades only with the whole minimap, like the floorplan — its opacity never
    /// pulses), while its tint cycles between two style colors in step with the fill pulse.
    /// The <see cref="SlideshowController"/> owns room and visibility (hidden while
    /// asleep, during transitions and overlays, and on slides tagged
    /// <see cref="SlideRoom.None"/>; re-shown when a slide settles into Idle).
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
            [Tooltip("Optional 'you are here' graphic; full alpha while this room is active, never pulses.")]
            public CanvasGroup youAreHere;
            [NonSerialized] public Image youAreHereImage;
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
            {
                if (fill.group != null)
                    fill.group.alpha = 0f;
                if (fill.youAreHere != null)
                {
                    fill.youAreHere.alpha = 0f;
                    fill.youAreHereImage = fill.youAreHere.GetComponent<Image>();
                }
            }
        }

        void Update()
        {
            float fade = style != null ? style.minimapFadeSeconds : 0.4f;
            float step = Time.deltaTime / Mathf.Max(fade, 1e-3f);
            float opacityMin = style != null ? style.minimapFillOpacityMin : 0.3f;
            float opacityMax = style != null ? style.minimapFillOpacityMax : 0.6f;
            float period = style != null ? style.minimapFillPulseSeconds : 2f;
            float pulse = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * Time.time / Mathf.Max(period, 1e-3f));
            float opacity = Mathf.Lerp(opacityMin, opacityMax, pulse);
            Color hereColor = style != null
                ? Color.Lerp(style.minimapYouAreHereColorA, style.minimapYouAreHereColorB, pulse)
                : Color.white;
            if (rootGroup != null)
            {
                float rootTarget = visible && currentRoom != SlideRoom.None ? 1f : 0f;
                if (!Mathf.Approximately(rootGroup.alpha, rootTarget))
                    rootGroup.alpha = Mathf.MoveTowards(rootGroup.alpha, rootTarget, step);
            }
            foreach (RoomFill fill in fills)
            {
                bool active = fill.room == currentRoom;
                if (fill.group != null)
                {
                    float target = active ? opacity : 0f;
                    if (!Mathf.Approximately(fill.group.alpha, target))
                        fill.group.alpha = Mathf.MoveTowards(fill.group.alpha, target, step);
                }
                if (fill.youAreHere != null)
                {
                    float target = active ? 1f : 0f;
                    if (!Mathf.Approximately(fill.youAreHere.alpha, target))
                        fill.youAreHere.alpha = Mathf.MoveTowards(fill.youAreHere.alpha, target, step);
                    if (fill.youAreHereImage != null && fill.youAreHereImage.color != hereColor)
                        fill.youAreHereImage.color = hereColor;
                }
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
