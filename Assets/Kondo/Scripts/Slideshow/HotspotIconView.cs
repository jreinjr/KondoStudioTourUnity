using UnityEngine;
using Kondo.Pointing;
using Kondo.UI;

namespace Kondo.Slideshow
{
    /// <summary>
    /// The small icon sitting on a hotspot's hover point: an <see cref="AnimatedCursorGraphic"/>
    /// (variants without the beckon fill — outline + hard progress fill only) whose fill, scale,
    /// and opacity track the active user's approach while its hotspot is hovered; non-hovered
    /// icons hold the small semitransparent base look. Spawned at runtime under the hotspot by
    /// <see cref="SlideHotspot.EnsureIcon"/> with <c>ignoreParentGroups</c> forced on — the
    /// hotspot's own CanvasGroup idles at 0.25 (and overlay-fades to 0), which must never dim
    /// the icon. Slide-level visibility comes from the tick cadence instead: the controller
    /// ticks icons only while Idle, so when the ticks stop (transition, overlay, sleep, style
    /// toggle off) the icon fades itself out, mirroring the stale-channel idiom of the
    /// magnetism / cursor-kind write-backs.
    /// </summary>
    public class HotspotIconView : MonoBehaviour
    {
        [Tooltip("Driven by the tick / self-expiry. ignoreParentGroups is forced on so the owning hotspot's highlight/overlay fades never bleed in.")]
        public CanvasGroup group;
        [Tooltip("The variant graphic (outline + progress fill per CursorKind; no beckon fill).")]
        public AnimatedCursorGraphic graphic;

        float lastTickTime = float.NegativeInfinity;
        float scale = 1f;
        // Idle-pulse phase (0..1), accumulated per tick rather than derived from Time.time so
        // long kiosk uptime never degrades it — the SweepFillGraphic idiom. All icons tick on
        // the same frames, so their pulses stay in sync.
        float pulsePhase01;

        void Awake()
        {
            if (group == null)
                group = GetComponent<CanvasGroup>();
            if (graphic == null)
                graphic = GetComponentInChildren<AnimatedCursorGraphic>(true);
            if (group != null)
            {
                group.ignoreParentGroups = true;
                group.alpha = 0f; // fade in from the first tick
            }
        }

        /// <summary>
        /// Drive the icon for one Idle frame. <paramref name="proximity01"/> is the active user's
        /// normalized depth (0 at the Hover line, 1 at the Select line) — the same value that
        /// fills the cursor and the row labels; it only engages while <paramref name="hovered"/>.
        /// Alpha and scale ease toward their targets so hover handoffs between adjacent
        /// hotspots (and the first tick after a transition) never pop.
        /// </summary>
        public void Tick(CursorKind kind, bool hovered, float proximity01, SlideshowStyle style)
        {
            lastTickTime = Time.time;
            if (style == null)
                return;
            float t = hovered ? Mathf.Clamp01(proximity01) : 0f;
            if (graphic != null)
            {
                graphic.SetKind(kind);
                graphic.SetProgress01(t);
            }
            float dt = Time.deltaTime;
            ((RectTransform)transform).sizeDelta = new Vector2(style.hotspotIconSize, style.hotspotIconSize);
            scale = Mathf.MoveTowards(scale,
                Mathf.Lerp(style.hotspotIconMinScale, style.hotspotIconMaxScale, t), dt * 4f);
            transform.localScale = Vector3.one * scale;
            // Idle pulse: the min alpha dips below its authored value and returns (subtractive
            // only — never above it). Riding the lerp's min end makes the dip fade out naturally
            // as the hovered icon's opacity climbs toward max.
            float minAlpha = style.hotspotIconMinAlpha;
            if (style.hotspotIconPulseSeconds > 0f && style.hotspotIconPulseAmount > 0f)
            {
                pulsePhase01 = Mathf.Repeat(pulsePhase01 + dt / style.hotspotIconPulseSeconds, 1f);
                float dip = style.hotspotIconPulseAmount * 0.5f * (1f - Mathf.Cos(pulsePhase01 * 2f * Mathf.PI));
                minAlpha = Mathf.Max(0f, minAlpha - dip);
            }
            if (group != null)
                group.alpha = Mathf.MoveTowards(group.alpha,
                    Mathf.Lerp(minAlpha, style.hotspotIconMaxAlpha, t), dt * 4f);
        }

        void Update()
        {
            // Self-expiry: the controller only ticks icons while Idle, so a stale tick means a
            // transition/overlay/sleep (or the style toggle went off) — fade out on our own.
            if (Time.time - lastTickTime > 0.1f && group != null && group.alpha > 0f)
                group.alpha = Mathf.MoveTowards(group.alpha, 0f, Time.deltaTime * 4f);
        }
    }
}
