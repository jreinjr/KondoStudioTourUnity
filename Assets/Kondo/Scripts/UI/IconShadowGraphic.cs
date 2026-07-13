using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace Kondo.UI
{
    /// <summary>
    /// Renders a soft drop shadow of a UI Image's sprite silhouette — the shadow layer behind
    /// each hotspot-icon variant. An <see cref="IMaterialModifier"/> over the shared
    /// Kondo/UI/IconShadow material: each Image gets one private material instance carrying the
    /// sprite's outer-UV rect and this component's blur geometry, so every variant can shadow its
    /// own sprite while sharing the shader.
    ///
    /// The component owns its RectTransform: <see cref="Apply"/> stretches it over the parent
    /// (variant root) inflated by <see cref="spread"/> + <see cref="blurRadius"/> per edge —
    /// spread dilates the silhouette outward so the shadow shows past the icon, blur adds the
    /// soft falloff room (the sprites have no transparent margin) — translated by <see cref="offset"/>.
    /// Shadow color/opacity go through Image.color → vertex color, so CanvasGroup fades and the
    /// idle pulse dim the shadow together with the icon.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Image))]
    public class IconShadowGraphic : MonoBehaviour, IMaterialModifier
    {
        [Tooltip("Shared material using the Kondo/UI/IconShadow shader (wired by the scene builder). " +
                 "This serialized reference is what keeps the shader in player builds — never swap " +
                 "it for a Shader.Find at runtime.")]
        public Material shadowMaterial;

        [Header("Shadow")]
        [Tooltip("Shadow tint; alpha is the shadow's peak opacity (written to Image.color).")]
        public Color color = new Color(0f, 0f, 0f, 0.45f);
        [Tooltip("Shadow offset from the icon, in local (design) units — baked into the rect.")]
        public Vector2 offset = new Vector2(0f, -6f);
        [Tooltip("Grow (+) or shrink (−) the shadow silhouette this many local units per edge " +
                 "BEFORE the blur — outward spread pushes the shadow past the icon at full " +
                 "opacity, where the blur falloff alone can be too faint to see.")]
        public float spread = 4f;
        [Tooltip("Blur radius in local (design) units — the soft falloff band beyond the (spread) silhouette.")]
        [Min(0f)] public float blurRadius = 8f;

        static readonly int OuterUVId = Shader.PropertyToID("_OuterUV");
        static readonly int PadUVId = Shader.PropertyToID("_PadUV");
        static readonly int RadiusUVId = Shader.PropertyToID("_RadiusUV");

        Graphic graphic;
        Material instance;
        Material instanceSource;

        /// <summary>
        /// Enforce the shadow's rect (parent rect inflated by spread + blurRadius per edge,
        /// shifted by offset) and Image config. Public so the scene builder can bake a correct
        /// prefab; all setters no-op on identical values, so re-running from OnEnable is cheap
        /// self-healing.
        /// </summary>
        public void Apply()
        {
            var rect = (RectTransform)transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            float inflate = spread + blurRadius;
            rect.offsetMin = offset - new Vector2(inflate, inflate);
            rect.offsetMax = offset + new Vector2(inflate, inflate);

            if (TryGetComponent(out Image image))
            {
                image.color = color;
                image.raycastTarget = false;
            }
        }

        public Material GetModifiedMaterial(Material baseMaterial)
        {
            if (!isActiveAndEnabled || shadowMaterial == null)
                return baseMaterial;

            // Prefer the incoming material when it already runs the shadow shader (e.g. a Mask's
            // stencil-configured wrapper, applied before this modifier) so its state is preserved;
            // otherwise substitute the shared shadow material.
            Material source = baseMaterial != null && baseMaterial.shader == shadowMaterial.shader
                ? baseMaterial
                : shadowMaterial;

            if (instance == null || instanceSource != source)
            {
                DestroyInstance();
                instance = new Material(source)
                {
                    name = source.name + " (IconShadow instance)",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                instanceSource = source;
            }

            Sprite sprite = TryGetComponent(out Image image) ? image.sprite : null;
            // _OuterUV = 0 is the shader's kill switch: no sprite → no shadow (not a dark square).
            instance.SetVector(OuterUVId, sprite != null ? DataUtility.GetOuterUV(sprite) : Vector4.zero);

            // The quad (from Apply) is the icon rect + spread + blurRadius per edge; the blur
            // margin is blurRadius, so the sprite stretches over the remaining icon+spread
            // region — that stretch IS the spread dilation, no shader parameter needed.
            Vector2 paddedSize = ((RectTransform)transform).rect.size;
            Vector2 silhouetteSize = Vector2.Max(paddedSize - 2f * new Vector2(blurRadius, blurRadius),
                                                 new Vector2(1e-3f, 1e-3f));
            instance.SetVector(PadUVId, new Vector4(blurRadius / Mathf.Max(paddedSize.x, 1e-3f),
                                                    blurRadius / Mathf.Max(paddedSize.y, 1e-3f), 0f, 0f));
            instance.SetVector(RadiusUVId, new Vector4(blurRadius / silhouetteSize.x,
                                                       blurRadius / silhouetteSize.y, 0f, 0f));
            return instance;
        }

        void OnEnable()
        {
            Apply();
            SetMaterialDirty();
        }

        // The instance is deliberately kept across disables: variant switches toggle this
        // GameObject constantly, and a disabled Graphic isn't rendered anyway — destroying here
        // would churn a native material alloc on every toggle.
        void OnDisable() => SetMaterialDirty();

        void OnDestroy() => DestroyInstance();

        // The pad/radius UV fractions depend on the rect size (icon size is style-driven).
        void OnRectTransformDimensionsChange() => SetMaterialDirty();

#if UNITY_EDITOR
        void OnValidate()
        {
            SetMaterialDirty();
            // RectTransform mutation warns inside OnValidate; defer, and skip persistent objects
            // (the prefab ASSET fires OnValidate on import/inspection — mutating it outside the
            // prefab-editing flow could get baked by an unrelated save).
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this == null || UnityEditor.EditorUtility.IsPersistent(this))
                    return;
                Apply();
            };
        }
#endif

        void SetMaterialDirty()
        {
            if (graphic == null)
                graphic = GetComponent<Graphic>();
            if (graphic != null)
                graphic.SetMaterialDirty();
        }

        void DestroyInstance()
        {
            if (instance == null)
                return;
            if (Application.isPlaying)
                Destroy(instance);
            else
                DestroyImmediate(instance);
            instance = null;
            instanceSource = null;
        }
    }
}
