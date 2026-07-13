using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Kondo.Pointing;

namespace Kondo.UI
{
    /// <summary>
    /// Visual for one user's pointer on the overlay canvas: positions itself from
    /// normalized screen UV, blends between active/inactive styles, fades via its
    /// CanvasGroup, and optionally leaves a short ghost trail.
    /// </summary>
    public class PointerCursorView : MonoBehaviour
    {
        [Header("References (wired by the scene builder)")]
        public RectTransform ringRect;
        public Image ringImage;
        public RectTransform dotRect;
        public Image dotImage;
        public CanvasGroup canvasGroup;

        [Header("Active Style")]
        public Color activeRingColor = Color.white;
        public Color activeDotColor = new Color(1f, 0.55f, 0.1f);
        [Tooltip("Cursor diameter in canvas pixels when active.")]
        [Min(4f)] public float activeSize = 80f;

        [Header("Inactive Style")]
        public Color inactiveRingColor = new Color(0.7f, 0.7f, 0.7f, 0.45f);
        public Color inactiveDotColor = new Color(0.9f, 0.9f, 0.9f, 0.6f);
        [Min(4f)] public float inactiveSize = 56f;

        [Tooltip("How strongly the per-user palette color tints the inactive cursor (0 = plain grey, 1 = full user color).")]
        [Range(0f, 1f)] public float userTintStrength = 0.6f;

        [Header("Overall Size Growth (driven by depth between the hover and select thresholds)")]
        [Tooltip("Overall cursor-size multiplier when the user is at the hover threshold (far).")]
        [Min(0.01f)] public float sizeScaleAtHover = 1f;

        [Tooltip("Overall cursor-size multiplier when the user is at the select threshold (close).")]
        [Min(0.01f)] public float sizeScaleAtSelect = 1f;

        [Header("Inner Dot Growth (driven by depth between the hover and select thresholds)")]
        [Tooltip("Inner dot size as a fraction of the ring when the user is at the hover threshold (far). 0 = a point.")]
        [Range(0f, 1f)] public float dotScaleAtHover = 0f;

        [Tooltip("Inner dot size as a fraction of the ring when the user is at the select threshold (close). 1 = fills the ring.")]
        [Range(0f, 1f)] public float dotScaleAtSelect = 1f;

        [Tooltip("Seconds to blend between active and inactive styles.")]
        [Min(0.01f)] public float styleLerpSeconds = 0.15f;

        [Header("Simple Mode")]
        [Tooltip("Dot diameter (canvas pixels) for an inactive user in Simple cursor mode.")]
        [Min(1f)] public float simpleDotSize = 28f;
        [Tooltip("Dot opacity for inactive users in Simple cursor mode.")]
        [Range(0f, 1f)] public float simpleInactiveAlpha = 0.4f;
        [Tooltip("Dot opacity for the active user in Simple cursor mode.")]
        [Range(0f, 1f)] public float simpleActiveAlpha = 0.8f;
        [Tooltip("Size multiplier applied to the active user's dot in Simple cursor mode.")]
        [Min(0.01f)] public float simpleActiveScale = 1.5f;

        [Header("Animated Simple Mode")]
        [Tooltip("Root-scale multiplier applied to the active user's variant graphic in Animated Simple cursor mode (smaller than the full Animated cursor).")]
        [Min(0.01f)] public float animatedSimpleScale = 0.6f;

        [Header("Animated Mode — inactive fallback")]
        [Tooltip("Plain dot shown only while this cursor is inactive (a non-active user); the variant " +
                 "graphic is hidden then. Tinted with the Inactive Style dot color. Animated cursor only — " +
                 "if left unwired on an animated cursor it is created automatically at runtime.")]
        public RectTransform inactiveDotRect;
        public Image inactiveDotImage;
        [Tooltip("Diameter of the inactive dot, in canvas pixels.")]
        [Min(1f)] public float inactiveDotSize = 28f;

        [Header("Trail (optional)")]
        public bool enableTrail = false;
        [Tooltip("Seconds between trail ghost stamps.")]
        [Min(0.01f)] public float trailInterval = 0.03f;
        [Tooltip("Seconds a trail ghost lives before fading out completely.")]
        [Min(0.05f)] public float trailLife = 0.25f;
        [Range(0f, 1f)] public float trailAlpha = 0.35f;
        [Range(2, 64)] public int trailCapacity = 12;

        class TrailGhost
        {
            public RectTransform Rect;
            public Image Image;
            public float Age;
            public bool Alive;
        }

        RectTransform rect;
        RectTransform canvasRect;
        bool isActive;
        /// <summary>True for the procedural variant cursor, which has no ring/dot and instead
        /// scales its whole root with the hover→select multiplier.</summary>
        bool isAnimated;
        float styleBlend;
        /// <summary>0 at the hover threshold (far), 1 at the select threshold (close); drives the inner dot's growth.</summary>
        float proximity;
        /// <summary>0 at the select line (close), 1 at the back-out line (far); drives the Backup variant's fill.</summary>
        float backoutProximity;
        /// <summary>Cursor look wanted by the hotspot currently aligned with this cursor (BeckonForward when none).</summary>
        CursorKind cursorKind = CursorKind.BeckonForward;
        /// <summary>Simple cursor mode (PointerCursorMode.Simple): one plain palette-tinted dot for
        /// every user — no ring, no depth growth; active differs only by opacity and scale. Set by
        /// the manager right after Init.</summary>
        bool simpleMode;
        /// <summary>Animated Simple cursor mode (PointerCursorMode.AnimatedSimple): the active user's
        /// variant cursor is restricted to BeckonForward/Backup and scaled by animatedSimpleScale;
        /// the inactive fallback dot takes the Simple look (palette color, simple sizes/alphas).
        /// Set by the manager right after Init.</summary>
        bool animatedSimpleMode;
        Color userTint = Color.white;
        float trailTimer;
        readonly List<TrailGhost> ghosts = new List<TrailGhost>();
        // The variant graphic (animated cursor only), auto-found so it's hidden while inactive
        // without needing to be wired.
        AnimatedCursorGraphic animatedGraphic;

        public void Init(RectTransform canvasRect)
        {
            this.canvasRect = canvasRect;
            rect = (RectTransform)transform;
            styleBlend = 0f;
            animatedGraphic = GetComponentInChildren<AnimatedCursorGraphic>(true);
            isAnimated = animatedGraphic != null;
            EnsureInactiveDot();
            ApplyStyle();
            ApplyActiveGraphicSwap();
        }

        /// <summary>
        /// Animated cursors need a plain dot to fall back to while inactive. If the prefab predates it
        /// (nothing wired), build one at runtime so the feature works regardless of prefab vintage. The
        /// classic ring/dot cursor — which has no beckon/fill — is left alone.
        /// </summary>
        void EnsureInactiveDot()
        {
            if (inactiveDotRect != null || animatedGraphic == null)
                return;

            var go = new GameObject("InactiveDot", typeof(RectTransform), typeof(Image));
            var dotRect = (RectTransform)go.transform;
            dotRect.SetParent(transform, false);
            dotRect.anchorMin = dotRect.anchorMax = new Vector2(0.5f, 0.5f);
            dotRect.pivot = new Vector2(0.5f, 0.5f);
            dotRect.anchoredPosition = Vector2.zero;
            dotRect.sizeDelta = new Vector2(inactiveDotSize, inactiveDotSize);
            var img = go.GetComponent<Image>();
            img.sprite = CircleSprite();
            img.raycastTarget = false;
            inactiveDotRect = dotRect;
            inactiveDotImage = img;
        }

        /// <summary>Position the cursor. uv outside 0..1 (edge-margin pinning) is clamped to the canvas.</summary>
        public void SetUV(Vector2 uv)
        {
            if (canvasRect == null)
                return;
            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
            rect.anchoredPosition = Vector2.Scale(uv, canvasRect.rect.size);
        }

        public void SetActive(bool active) => isActive = active;

        /// <summary>Switch this view to the Simple look (see <see cref="simpleMode"/>). Called by the manager after Init.</summary>
        public void SetSimpleMode(bool simple) => simpleMode = simple;

        /// <summary>Switch this view to the Animated Simple look (see <see cref="animatedSimpleMode"/>). Called by the manager after Init.</summary>
        public void SetAnimatedSimpleMode(bool animatedSimple) => animatedSimpleMode = animatedSimple;

        public void SetAlpha(float alpha)
        {
            if (canvasGroup != null)
                canvasGroup.alpha = alpha;
        }

        public void SetUserTint(Color tint) => userTint = tint;

        /// <summary>Depth progress 0..1: 0 at the hover threshold (far), 1 at the select threshold (close). Grows the inner dot.</summary>
        public void SetProximity(float t01) => proximity = Mathf.Clamp01(t01);

        /// <summary>Back-out progress 0..1: 0 at the select line (close), 1 at the back-out line (far). Drives the Backup variant's fill.</summary>
        public void SetBackoutProximity(float t01) => backoutProximity = Mathf.Clamp01(t01);

        /// <summary>Cursor look wanted by the aligned hotspot (BeckonForward when none). Selects the animated cursor's variant.</summary>
        public void SetCursorKind(CursorKind kind) => cursorKind = kind;

        void Update()
        {
            float target = isActive ? 1f : 0f;
            styleBlend = Mathf.MoveTowards(styleBlend, target, Time.deltaTime / Mathf.Max(styleLerpSeconds, 1e-3f));
            ApplyStyle();
            ApplyActiveGraphicSwap();
            DriveAnimated();
            UpdateTrail();
        }

        /// <summary>
        /// Animated cursor only: show the variant graphic while this cursor is the active user,
        /// and a plain dot while it is inactive. A no-op on the classic ring/dot cursor (nothing wired).
        /// </summary>
        void ApplyActiveGraphicSwap()
        {
            // Only the animated cursor has an inactive dot; the classic ring/dot cursor leaves it
            // null and is left untouched. The isAnimated gate also covers a stale animated prefab
            // with a dot but no variant graphic (pre-upgrade): without it the swap would hide the
            // dot for the active user with nothing to show instead.
            if (!isAnimated || inactiveDotRect == null)
                return;

            // Active user: the variant graphic is shown. Inactive: hide it and show the plain dot instead.
            SetGoActive(animatedGraphic != null ? animatedGraphic.gameObject : null, isActive);
            if (inactiveDotRect.gameObject.activeSelf == isActive)
                inactiveDotRect.gameObject.SetActive(!isActive);
        }

        static void SetGoActive(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
                go.SetActive(active);
        }

        // Simple filled-circle sprite for the runtime-created inactive dot, generated once and shared.
        static Sprite s_circleSprite;
        static Sprite CircleSprite()
        {
            if (s_circleSprite != null)
                return s_circleSprite;

            const int size = 64;
            const float r = size * 0.5f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "CursorDot" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x + 0.5f - r) * (x + 0.5f - r) + (y + 0.5f - r) * (y + 0.5f - r));
                    float a = Mathf.Clamp01(r - d); // 1px antialiased edge
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            s_circleSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            s_circleSprite.name = "CursorDot";
            return s_circleSprite;
        }

        void DriveAnimated()
        {
            // Inactive cursors have the variant graphic deactivated (ApplyActiveGraphicSwap), so
            // there is nothing to drive; OnEnable re-applies state when the cursor becomes active.
            if (animatedGraphic == null || !isActive)
                return;
            // Backup mode (Overlay / auto-advance hold) overrides the hotspot's kind: the Backup
            // variant shows and its hard fill tracks back-out progress — empty at the select line,
            // full at the back-out line — so the fill follows the user's step-back to exit.
            bool backup = AnimatedCursorGraphic.BackupMode;
            // Animated Simple: only the two beckon looks — hotspot-specific kinds are ignored.
            CursorKind forward = animatedSimpleMode ? CursorKind.BeckonForward : cursorKind;
            animatedGraphic.SetKind(backup ? CursorKind.Backup : forward);
            animatedGraphic.SetProgress01(backup ? backoutProximity : proximity);
        }

        void ApplyStyle()
        {
            if (simpleMode)
            {
                // One plain dot per user: the palette color at BOTH states (the active user keeps
                // its color, never the flat active white/orange), differing only by opacity and
                // scale. No ring, no depth-proximity growth — that feedback lives on the hovered
                // hotspot's icon instead.
                if (ringImage != null)
                    ringImage.enabled = false;
                if (dotImage != null)
                {
                    Color c = userTint;
                    c.a = Mathf.Lerp(simpleInactiveAlpha, simpleActiveAlpha, styleBlend);
                    dotImage.color = c;
                }
                if (dotRect != null)
                {
                    float s = simpleDotSize * Mathf.Lerp(1f, simpleActiveScale, styleBlend);
                    dotRect.sizeDelta = new Vector2(s, s);
                }
                return;
            }

            Color tintedRing = Color.Lerp(inactiveRingColor,
                new Color(userTint.r, userTint.g, userTint.b, inactiveRingColor.a), userTintStrength);
            Color tintedDot = Color.Lerp(inactiveDotColor,
                new Color(userTint.r, userTint.g, userTint.b, inactiveDotColor.a), userTintStrength);

            if (ringImage != null)
                ringImage.color = Color.Lerp(tintedRing, activeRingColor, styleBlend);
            if (dotImage != null)
                dotImage.color = Color.Lerp(tintedDot, activeDotColor, styleBlend);

            // Inactive-fallback dot (animated cursor): only ever visible while inactive, so it
            // doesn't blend toward the active style. Animated Simple takes the Simple look (full
            // palette color, simple size/alpha) instead of the plain inactive tint.
            if (inactiveDotImage != null)
            {
                Color dotColor = tintedDot;
                if (animatedSimpleMode)
                {
                    dotColor = userTint;
                    dotColor.a = simpleInactiveAlpha;
                }
                inactiveDotImage.color = dotColor;
            }
            if (inactiveDotRect != null)
            {
                float dotDiameter = animatedSimpleMode ? simpleDotSize : inactiveDotSize;
                inactiveDotRect.sizeDelta = new Vector2(dotDiameter, dotDiameter);
            }

            float overallScale = Mathf.Lerp(sizeScaleAtHover, sizeScaleAtSelect, proximity);

            // Animated cursor: no ring/dot to resize, so drive the overall size by scaling the whole
            // root with the same hover→select multiplier (× the Animated Simple shrink). Blend it out
            // to 1 while inactive so the plain inactive-fallback dot keeps its authored size.
            if (isAnimated && rect != null)
            {
                float activeScale = overallScale * (animatedSimpleMode ? animatedSimpleScale : 1f);
                rect.localScale = Vector3.one * Mathf.Lerp(1f, activeScale, styleBlend);
            }

            float size = Mathf.Lerp(inactiveSize, activeSize, styleBlend);
            size *= overallScale;
            if (ringRect != null)
                ringRect.sizeDelta = new Vector2(size, size);
            if (dotRect != null)
            {
                float dotFraction = Mathf.Lerp(dotScaleAtHover, dotScaleAtSelect, proximity);
                float dotSize = size * dotFraction;
                dotRect.sizeDelta = new Vector2(dotSize, dotSize);
            }
        }

        void UpdateTrail()
        {
            float dt = Time.deltaTime;
            for (int i = 0; i < ghosts.Count; i++)
            {
                TrailGhost g = ghosts[i];
                if (!g.Alive)
                    continue;
                g.Age += dt;
                if (g.Age >= trailLife)
                {
                    g.Alive = false;
                    g.Image.enabled = false;
                    continue;
                }
                float life = 1f - g.Age / trailLife;
                Color c = g.Image.color;
                c.a = trailAlpha * life * (canvasGroup != null ? canvasGroup.alpha : 1f);
                g.Image.color = c;
                g.Rect.localScale = Vector3.one * Mathf.Lerp(0.4f, 1f, life);
            }

            if (!enableTrail || canvasGroup == null || canvasGroup.alpha < 0.05f)
                return;

            trailTimer += dt;
            if (trailTimer >= trailInterval)
            {
                trailTimer = 0f;
                StampGhost();
            }
        }

        void StampGhost()
        {
            TrailGhost ghost = null;
            for (int i = 0; i < ghosts.Count; i++)
            {
                if (!ghosts[i].Alive)
                {
                    ghost = ghosts[i];
                    break;
                }
            }

            if (ghost == null)
            {
                if (ghosts.Count >= trailCapacity)
                    return;
                var go = new GameObject("TrailGhost", typeof(RectTransform), typeof(Image));
                var ghostRect = (RectTransform)go.transform;
                ghostRect.SetParent(rect.parent, false);
                ghostRect.SetAsFirstSibling();
                ghostRect.anchorMin = ghostRect.anchorMax = Vector2.zero;
                var img = go.GetComponent<Image>();
                img.raycastTarget = false;
                ghost = new TrailGhost { Rect = ghostRect, Image = img };
                ghosts.Add(ghost);
            }

            ghost.Alive = true;
            ghost.Age = 0f;
            ghost.Image.enabled = true;
            ghost.Image.sprite = dotImage != null ? dotImage.sprite : null;
            Color baseColor = dotImage != null ? dotImage.color : Color.white;
            baseColor.a = trailAlpha;
            ghost.Image.color = baseColor;
            ghost.Rect.sizeDelta = dotRect != null ? dotRect.sizeDelta : new Vector2(20f, 20f);
            ghost.Rect.anchoredPosition = rect.anchoredPosition;
            ghost.Rect.localScale = Vector3.one;
        }

        void OnDestroy()
        {
            foreach (TrailGhost g in ghosts)
                if (g.Rect != null)
                    Destroy(g.Rect.gameObject);
        }
    }
}
