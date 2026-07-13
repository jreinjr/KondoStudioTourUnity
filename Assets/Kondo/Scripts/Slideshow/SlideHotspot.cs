using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Kondo.Pointing;

namespace Kondo.Slideshow
{
    public enum HotspotAction
    {
        Transition,
        ShowOverlay,
    }

    /// <summary>
    /// A hoverable hotspot that triggers once the cursor has dwelt near its point
    /// long enough. The graphic is typically a full-screen alpha PNG, so hover is
    /// detected against a 2D point + radius rather than the rect. Firing either
    /// transitions to another slide or reveals an in-slide overlay (mask/text).
    /// Opacity and the radial indicator track dwell progress.
    /// </summary>
    public class SlideHotspot : MonoBehaviour
    {
        public SlideshowStyle style;
        public CanvasGroup group;
        public Image image;
        public DwellIndicator indicator;

        [Header("Hotspot Type")]
        [Tooltip("The cursor look shown while this option is the one aligned with the user: a directional " +
                 "beckon (NavLeft/NavRight/NavUp), Investigate, etc. Investigate also drives the bottom-row " +
                 "label prefab used for this option and whether that label is drawn (navigation labels are " +
                 "invisible spacers — the in-image graphic is their visible feedback). It does NOT change " +
                 "firing behavior, which stays driven by 'action'.")]
        public CursorKind cursorKind = CursorKind.NavLeft;

        [Tooltip("Icon shown at this hotspot's hover point (outline + approach fill; the beckon-less " +
                 "cousin of the animated cursor). Independent of cursorKind. Globally enabled and " +
                 "styled on the SlideshowStyle asset ('Hotspot Icons').")]
        public CursorKind iconKind = CursorKind.Dot;

        // Legacy hotspot-type flags, superseded by cursorKind. Consumed & cleared by the
        // 'Kondo/Migrate Hotspot Cursor Kinds' menu; nothing else reads them.
        [HideInInspector] public bool isInvestigation;
        [HideInInspector] public bool arrowPointsRight;

        /// <summary>Investigation-flavored option (drives the bottom-row label prefab + visibility).</summary>
        public bool IsInvestigation => cursorKind == CursorKind.Investigate;

        [Header("Row Placeholder")]
        [Tooltip("Make this a blank, non-interactive bottom-row spacer: it reserves a slot in the selection row " +
                 "(keeping the other options aligned) but shows no label and can never be hovered or fired. " +
                 "E.g. lay a 2-option slide out as 3 with the middle blank — just add a placeholder child between " +
                 "the two real hotspots. In the in-image selection mode it is simply invisible and inert.")]
        public bool isPlaceholder;

        [Header("Visibility")]
        [Tooltip("Pin this hotspot's bottom-row label (the on-screen floor button) at zero opacity. The label " +
                 "object keeps its layout slot and the hotspot still hovers/fires — it just draws nothing, like " +
                 "a navigation label. Only matters for Investigate hotspots (nav labels are already invisible).")]
        public bool hideFloorButton;
        [Tooltip("Pin the in-image highlight graphic at zero opacity (via its CanvasGroup, so the in-image dwell " +
                 "ring hides with it). The hotspot stays fully interactive: hover, dwell, firing, and the " +
                 "bottom-row label feedback are unchanged.")]
        public bool hideInImageOverlayGraphic;

        [Header("Hover Point")]
        [Tooltip("Hover point in normalized rect coordinates (0..1, bottom-left origin). Drag the scene-view handle.")]
        public Vector2 point = new Vector2(0.5f, 0.5f);
        public bool overrideRadius;
        [Min(1f)] public float radiusOverride = 150f;

        [Header("Horizontal Extent (horizontal-only pointing)")]
        [Tooltip("Author this hotspot's horizontal hover extent (normalized screen X, 0 = left edge, " +
                 "1 = right edge) instead of its default zone edges: the midpoints to the neighboring " +
                 "zone centers, with the screen edges outermost. The zone's center — the cursor's " +
                 "snap peak — sits at the authored hover point's X either way (clamped into an " +
                 "authored extent). A pointer between the two lines hovers this hotspot; gaps between " +
                 "extents hover nothing, and where extents overlap the already-hovered hotspot " +
                 "keeps the pointer, else the zone whose center is nearest wins. Only honored " +
                 "while the interaction settings' Use Hotspot Extents toggle is on (off = every " +
                 "hotspot keeps the derived midpoint edges). Drag the scene-view line handles. " +
                 "Ignored by the BottomRow selection mode's label layout, which stays equal-width.")]
        public bool overrideExtent;
        [Range(0f, 1f)] public float extentMinOverride = 0.25f;
        [Range(0f, 1f)] public float extentMaxOverride = 0.75f;

        [Header("Action")]
        public HotspotAction action = HotspotAction.Transition;
        public SlideTransitionTarget target = new SlideTransitionTarget();

        [Header("Label")]
        [Tooltip("Name shown in the bottom-row selection mode. Falls back to the target slide's name, then this object's name.")]
        public string label;
        [Tooltip("Direction the bottom-row label's secondary background fill grows as the user approaches select range. " +
                 "Authored here (not on the row-item prefab) because that prefab is instantiated at runtime and can't take scene edits.")]
        public RowFillDirection fillDirection = RowFillDirection.LeftToRight;

        [Header("Overlay (ShowOverlay action)")]
        [Tooltip("Elements (focus mask, text block) revealed by this hotspot. Listed elements are excluded from the slide's enter fades automatically.")]
        public SlideFadeInElement[] overlayElements;
        public bool overrideOverlayDuration;
        [Min(0f)] public float overlayDurationOverride = 6f;
        [Tooltip("Override the zoom level this hotspot zooms to (1 = no zoom): the overlay zoom for ShowOverlay, " +
                 "or the departing slide's zoom for a Crossfade/FadeThroughBlack transition. " +
                 "Otherwise uses the style's overlayZoomScale.")]
        public bool overrideOverlayZoom;
        [Min(1f)] public float overlayZoomScaleOverride = 1.1f;

        [Header("Dwell Override")]
        public bool overrideDwell;
        [Min(0.05f)] public float dwellSecondsOverride = 0.8f;

        float dwell01;
        float highlight01;
        // RequireReentry guard: stays false until the cursor is seen off this hotspot at least
        // once since the last ResetDwell (i.e. since the slide loaded / an overlay closed), so a
        // cursor parked over the spot from the previous slide can't immediately re-dwell.
        bool sawReleaseSinceReset;

        public float Dwell01 => dwell01;
        /// <summary>
        /// Visual highlight level (0..1) driving the in-image alpha and the bottom-row label
        /// background. Tracks the dwell curve in the Select zone, but snaps to 1 on a Hover-zone
        /// hover (highlight without dwell), so the choice previews before the dwell ring appears.
        /// </summary>
        public float Highlight01 => highlight01;
        /// <summary>True while a pointer holds this hotspot (including the hysteresis annulus).</summary>
        public bool IsHovered { get; private set; }

        /// <summary>True for a blank bottom-row spacer (see <see cref="isPlaceholder"/>).</summary>
        public bool IsPlaceholder => isPlaceholder;
        /// <summary>False for placeholders — they are never hovered, highlighted, or fired.</summary>
        public bool IsInteractable => !isPlaceholder;

        /// <summary>
        /// Whether this hotspot drives its own in-image radial dwell indicator. The bottom-row
        /// selector turns this off and shows the ring on the label instead (the in-image
        /// highlight graphic still brightens). Reset to true on each fresh slide instance.
        /// </summary>
        public bool DriveIndicator { get; set; } = true;

        /// <summary>Text used by the bottom-row selector: explicit label, else target slide name, else object name.</summary>
        public string DisplayLabel =>
            !string.IsNullOrEmpty(label) ? label
            : target != null && target.targetSlide != null ? target.targetSlide.name
            : name;

        /// <summary>
        /// <see cref="DisplayLabel"/> normalized for the helper text: lower-cased and with a
        /// leading "to " stripped, so "To Drying Room" reads "drying room" (avoiding
        /// "Proceeding to to drying room").
        /// </summary>
        public string ProceedLabel
        {
            get
            {
                string s = (DisplayLabel ?? string.Empty).Trim().ToLowerInvariant();
                if (s.StartsWith("to "))
                    s = s.Substring(3).TrimStart();
                return s;
            }
        }

        public RectTransform Rect => (RectTransform)transform;
        public SlideTransitionTarget Target => target;
        public float Radius => overrideRadius || style == null ? radiusOverride : style.hotspotRadius;
        public float OverlayDuration => overrideOverlayDuration || style == null ? overlayDurationOverride : style.overlayDurationSeconds;
        public float OverlayZoomScale => overrideOverlayZoom || style == null ? overlayZoomScaleOverride : style.overlayZoomScale;

        float DwellSeconds => overrideDwell || style == null ? dwellSecondsOverride : style.dwellSeconds;

        /// <summary>
        /// Resting CanvasGroup alpha: the style's idle alpha, or 0 for an invisible placeholder or a
        /// hidden in-image graphic. Every resting alpha write (ApplyStyle, ResetDwell, the controller's
        /// overlay-close fade) funnels through this, so hideInImageOverlayGraphic holds there for free.
        /// </summary>
        public float IdleAlpha => isPlaceholder || hideInImageOverlayGraphic ? 0f : (style != null ? style.hotspotIdleAlpha : 0.25f);

        /// <summary>The hover point in world space (overlay canvas world == screen pixels at scale 1).</summary>
        public Vector3 PointWorld
        {
            get
            {
                var corners = new Vector3[4];
                Rect.GetWorldCorners(corners); // 0 BL, 1 TL, 2 TR, 3 BR
                return corners[0] + (corners[3] - corners[0]) * point.x + (corners[1] - corners[0]) * point.y;
            }
        }

        public Vector2 ScreenPoint => RectTransformUtility.WorldToScreenPoint(null, PointWorld);

        /// <summary>Hover radius in screen pixels (canvas-unit radius times the canvas scale factor).</summary>
        public float ScreenRadius => Radius * transform.lossyScale.x;

        /// <summary>
        /// Effective horizontal floor zones (normalized screen X: x = min, y = center, z = max)
        /// for <paramref name="hotspots"/> — a slide's interactable hotspots in hierarchy order.
        /// The one zone definition shared by the horizontal-only hover hit-test and the
        /// SpineHotspotLerp cursor's snap influence, so the hovered hotspot is always the one the
        /// cursor is pulled toward. The center — the snap peak — is always the hotspot's authored
        /// hover point X (clamped into an authored extent). A hotspot with an authored extent
        /// keeps those edges verbatim while <paramref name="useAuthored"/> (the interaction
        /// settings' Use Hotspot Extents toggle); otherwise its edges sit at the midpoints
        /// between adjacent zone centers, with the screen edges outermost. Point X is normalized
        /// against the slide root rect (== screen X at runtime, where slides are full-stretch),
        /// so this also works in the prefab stage.
        /// </summary>
        public static void GetEffectiveZones01(IReadOnlyList<SlideHotspot> hotspots, bool useAuthored, List<Vector3> zones01)
        {
            zones01.Clear();
            int n = hotspots.Count;
            if (n == 0)
                return;
            Slide slide = hotspots[0].GetComponentInParent<Slide>();
            RectTransform rect = slide != null ? (RectTransform)slide.transform : hotspots[0].Rect;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners); // 0 BL, 3 BR; the canvas is axis-aligned
            zoneCenterScratch.Clear();
            for (int i = 0; i < n; i++)
            {
                SlideHotspot h = hotspots[i];
                float c = Mathf.InverseLerp(corners[0].x, corners[3].x, h.PointWorld.x);
                if (useAuthored && h.overrideExtent)
                    c = Mathf.Clamp(c, Mathf.Min(h.extentMinOverride, h.extentMaxOverride),
                                       Mathf.Max(h.extentMinOverride, h.extentMaxOverride));
                zoneCenterScratch.Add(c);
            }
            for (int i = 0; i < n; i++)
            {
                SlideHotspot h = hotspots[i];
                if (useAuthored && h.overrideExtent)
                {
                    zones01.Add(new Vector3(Mathf.Min(h.extentMinOverride, h.extentMaxOverride),
                                            zoneCenterScratch[i],
                                            Mathf.Max(h.extentMinOverride, h.extentMaxOverride)));
                    continue;
                }
                float min = i == 0 ? 0f : (zoneCenterScratch[i - 1] + zoneCenterScratch[i]) * 0.5f;
                float max = i == n - 1 ? 1f : (zoneCenterScratch[i] + zoneCenterScratch[i + 1]) * 0.5f;
                zones01.Add(new Vector3(min, zoneCenterScratch[i], max));
            }
        }

        static readonly List<float> zoneCenterScratch = new List<float>();

        void Awake()
        {
            ApplyStyle();
            PositionIndicator();
        }

        /// <summary>
        /// Advance or drain the dwell and update the highlight. Dwell only accumulates (and the
        /// ring only shows) when <paramref name="dwellEnabled"/> — the Select zone; a Hover-zone
        /// hover (hovered but not dwellEnabled) highlights without dwelling. When
        /// <paramref name="requireRelease"/> (the RequireReentry guard), dwell is also held off
        /// until the cursor has been seen off this hotspot at least once since the last reset.
        /// <paramref name="dwellSecondsOverride"/> &gt; 0 replaces the style/per-hotspot dwell
        /// duration (the floor-button settle delay). <paramref name="externalHighlight01"/>
        /// &gt;= 0 drives the pre-dwell highlight continuously (the floor-button approach fade,
        /// 0 = idle/invisible, 1 = full preview) instead of the default snap-to-full on hover.
        /// Returns true exactly once, on the frame dwell completes.
        /// </summary>
        public bool UpdateHover(bool hovered, bool dwellEnabled, bool requireRelease, float dt,
                                float dwellSecondsOverride = -1f, float externalHighlight01 = -1f)
        {
            if (isPlaceholder)
            {
                // Blank row spacer: inert and invisible no matter what hover bookkeeping arrives.
                IsHovered = false;
                dwell01 = 0f;
                highlight01 = 0f;
                if (group != null)
                    group.alpha = 0f;
                return false;
            }

            if (!hovered)
                sawReleaseSinceReset = true; // an off-hotspot frame satisfies the re-entry guard

            IsHovered = hovered;
            bool canDwell = hovered && dwellEnabled && (!requireRelease || sawReleaseSinceReset);
            float before = dwell01;
            float rate = dt / (dwellSecondsOverride > 0f ? dwellSecondsOverride : DwellSeconds);
            float decay = style != null ? style.dwellDecayMultiplier : 2f;
            dwell01 = canDwell
                ? Mathf.Min(1f, dwell01 + rate)
                : Mathf.Max(0f, dwell01 - rate * decay);

            // Hover-zone hover = full highlight without dwell (or the externally driven
            // approach strength when supplied); otherwise track the dwell curve.
            float blend = style != null ? style.dwellAlphaCurve.Evaluate(dwell01) : dwell01;
            highlight01 = (hovered && !dwellEnabled)
                ? (externalHighlight01 >= 0f ? externalHighlight01 : 1f)
                : blend;

            float max = style != null ? style.hotspotHoverMaxAlpha : 0.85f;
            float preview = style != null ? style.investigationPreviewAlpha : 0.55f;
            // Every hotspot's in-image graphic is invisible at rest (IdleAlpha) and lights up with
            // proximity: the preview alpha while highlighted without dwelling (approach alignment /
            // stepped on but disarmed), then brighter — preview toward the hover max — as the
            // settle/dwell fills. (Navigation row labels are invisible spacers, so the in-image
            // graphic is the only visible feedback for navigation hotspots.)
            float alpha;
            if (hovered && !dwellEnabled)
                alpha = externalHighlight01 >= 0f
                    ? Mathf.Lerp(IdleAlpha, preview, externalHighlight01)
                    : preview;
            else
                alpha = Mathf.Lerp(hovered ? preview : IdleAlpha, max, blend);
            // hideInImageOverlayGraphic pins the graphic invisible but the dwell/highlight
            // bookkeeping above stays live — the bottom-row label feedback and firing depend on it.
            if (group != null)
                group.alpha = hideInImageOverlayGraphic ? 0f : alpha;
            if (indicator != null && DriveIndicator)
                indicator.SetProgress(dwell01);

            return canDwell && dwell01 >= 1f && before < 1f;
        }

        public void ResetDwell(bool snapAlpha = true)
        {
            dwell01 = 0f;
            highlight01 = 0f;
            IsHovered = false;
            sawReleaseSinceReset = false; // re-arm the re-entry guard for the fresh slide/overlay
            if (snapAlpha && group != null)
                group.alpha = IdleAlpha;
            if (indicator != null)
                indicator.HideImmediate();
        }

        public void ApplyStyle()
        {
            if (isPlaceholder)
            {
                // Blank spacer: no graphic, no presence.
                if (image != null)
                    image.enabled = false;
                if (group != null)
                    group.alpha = 0f;
                return;
            }
            if (style == null)
                return;
            if (image != null)
            {
                image.enabled = true; // in case this was toggled back from a placeholder
                Color c = style.hotspotColor;
                c.a = 1f; // visibility is driven by the CanvasGroup, not the image alpha
                image.color = c;
                image.raycastTarget = false;
            }
            if (group != null)
                group.alpha = IdleAlpha;
        }

        /// <summary>Keep the radial indicator sitting on the hover point.</summary>
        public void PositionIndicator()
        {
            if (indicator != null)
                indicator.transform.position = PointWorld;
        }

        // Runtime hover-point icon (see HotspotIconView). Spawned lazily so slides authored
        // before the feature — and styles without the prefab — need no migration.
        HotspotIconView icon;

        /// <summary>
        /// Spawn (once) and position the hover-point icon. Called from <see cref="Slide.ResetForEntry"/>
        /// next to <see cref="PositionIndicator"/> — the root rect is final by then (Awake runs too
        /// early for <see cref="PointWorld"/>). Spawns even while the style toggle is off so a live
        /// toggle needs no respawn; visibility is the tick's job.
        /// </summary>
        public void EnsureIcon()
        {
            if (!IsInteractable || style == null || style.hotspotIconPrefab == null)
                return;
            if (icon == null)
            {
                icon = Instantiate(style.hotspotIconPrefab, transform);
                icon.name = "HotspotIcon";
                icon.transform.SetAsLastSibling();
            }
            icon.transform.position = PointWorld;
        }

        /// <summary>Per-Idle-frame icon drive; see <see cref="HotspotIconView.Tick"/>.</summary>
        public void TickIcon(float proximity01)
        {
            if (icon != null)
                icon.Tick(iconKind, IsHovered, proximity01, style);
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            point.x = Mathf.Clamp01(point.x);
            point.y = Mathf.Clamp01(point.y);
            if (group == null)
                group = GetComponent<CanvasGroup>();
            if (image == null)
                image = GetComponent<Image>();
            if (action == HotspotAction.Transition && overlayElements != null && overlayElements.Length > 0)
                Debug.LogWarning($"[SlideHotspot] {name}: overlay elements are assigned but the action is Transition — they will never show. Did you mean ShowOverlay?", this);
            if (cursorKind == CursorKind.Backup)
                Debug.LogWarning($"[SlideHotspot] {name}: Backup is the cursor's global step-back state (overlays / auto-advance holds drive it) — " +
                                 "authored on a hotspot it shows the step-back look while the fill still tracks approach, an inverted cue. Pick a Nav/Investigate kind.", this);
            if (overrideExtent && extentMaxOverride < extentMinOverride)
                (extentMinOverride, extentMaxOverride) = (extentMaxOverride, extentMinOverride);
            ApplyStyle();
        }

        /// <summary>
        /// Editor-only: the world-space endpoints of this hotspot's effective floor-zone lines
        /// (authored extent honored, else the derived point-centered zone among the slide's
        /// interactable hotspots), spanning the slide rect vertically. Uses the slide root's rect
        /// (screen-sized); falls back to this hotspot's own rect outside a Slide (both are
        /// full-stretch in practice). Public (not internal) because the custom editor lives in
        /// Assembly-CSharp-Editor.
        /// </summary>
        public void GetExtentWorldLines(out Vector3 minBottom, out Vector3 minTop, out Vector3 maxBottom, out Vector3 maxTop)
        {
            float min01 = 0f, max01 = 1f;
            Slide slide = GetComponentInParent<Slide>();
            if (overrideExtent)
            {
                min01 = Mathf.Min(extentMinOverride, extentMaxOverride);
                max01 = Mathf.Max(extentMinOverride, extentMaxOverride);
            }
            else if (slide != null)
            {
                // Live query: the Awake cache doesn't exist at edit time.
                var siblings = new List<SlideHotspot>();
                foreach (SlideHotspot h in slide.GetComponentsInChildren<SlideHotspot>(true))
                    if (h.IsInteractable)
                        siblings.Add(h);
                int index = siblings.IndexOf(this);
                if (index >= 0)
                {
                    var zones = new List<Vector3>();
                    GetEffectiveZones01(siblings, useAuthored: true, zones);
                    min01 = zones[index].x;
                    max01 = zones[index].z;
                }
            }
            RectTransform rect = slide != null ? (RectTransform)slide.transform : Rect;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners); // 0 BL, 1 TL, 2 TR, 3 BR
            minBottom = Vector3.Lerp(corners[0], corners[3], min01);
            minTop = Vector3.Lerp(corners[1], corners[2], min01);
            maxBottom = Vector3.Lerp(corners[0], corners[3], max01);
            maxTop = Vector3.Lerp(corners[1], corners[2], max01);
        }

        void OnDrawGizmosSelected()
        {
            if (isPlaceholder)
            {
                UnityEditor.Handles.color = Color.gray;
                UnityEditor.Handles.Label(PointWorld, "row placeholder (blank slot)");
                return;
            }

            Vector3 world = PointWorld;
            float worldRadius = Radius * transform.lossyScale.x;

            // Horizontal hover extent: two vertical lines spanning the slide. Cyan = authored
            // (honored while the interaction settings' Use Hotspot Extents toggle is on),
            // gray = the derived point-centered zone (the default when nothing is authored).
            GetExtentWorldLines(out Vector3 minBottom, out Vector3 minTop, out Vector3 maxBottom, out Vector3 maxTop);
            UnityEditor.Handles.color = overrideExtent ? Color.cyan : new Color(0.6f, 0.6f, 0.6f, 0.8f);
            UnityEditor.Handles.DrawLine(minBottom, minTop);
            UnityEditor.Handles.DrawLine(maxBottom, maxTop);

            UnityEditor.Handles.color = Color.cyan;
            UnityEditor.Handles.DrawWireDisc(world, Vector3.forward, worldRadius);
            string kind = cursorKind.ToString();
            string caption = action == HotspotAction.ShowOverlay
                ? $"[{kind}] overlay: {DisplayLabel}"
                : target != null && target.targetSlide != null
                    ? $"[{kind}] {DisplayLabel} → {target.targetSlide.name}"
                    : $"[{kind}] {DisplayLabel} → (no target)";
            UnityEditor.Handles.Label(world + Vector3.up * worldRadius, caption);
        }
#endif
    }
}
