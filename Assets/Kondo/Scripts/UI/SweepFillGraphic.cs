using UnityEngine;
using UnityEngine.UI;

namespace Kondo.UI
{
    /// <summary>
    /// Animates a UI Image's opacity as pulsing sine waves that sweep across the sprite in a
    /// configurable direction — the cursor's "beckon". An <see cref="IMaterialModifier"/> over the
    /// shared Kondo/UI/SweepFill material: each Image gets one private material instance carrying
    /// this component's parameters, so every variant can sweep its own way while sharing the
    /// shader.
    ///
    /// In play mode the wave phase is accumulated here (wrapped to one cycle) and pushed to the
    /// material each frame — the shader's own _Time.y clock loses float precision after a day or
    /// two of kiosk uptime, quantizing the pulse into visible steps. In the editor the shader
    /// falls back to _Time so the pulse previews with the Scene view's "Animated Materials"
    /// toggle on; a frozen mid-pulse look without it is expected, not a bug.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Image))]
    public class SweepFillGraphic : MonoBehaviour, IMaterialModifier
    {
        [Tooltip("Shared material using the Kondo/UI/SweepFill shader (wired by the scene builder). " +
                 "This serialized reference is what keeps the shader in player builds — never swap " +
                 "it for a Shader.Find at runtime.")]
        public Material sweepMaterial;

        [Header("Sweep")]
        [Tooltip("Direction the opacity waves travel, in degrees: 0 = right, 90 = up, 180 = left, 270 = down.")]
        public float sweepDirDegrees = 90f;
        [Tooltip("Wavelength in sprite-UV units (1 = one full wave across the sprite; much larger ≈ a whole-sprite pulse).")]
        [Min(0.01f)] public float wavelengthUV = 0.5f;
        [Tooltip("Pulse cycles per second.")]
        [Min(0f)] public float frequency = 1.5f;
        [Tooltip("Opacity at the dim end of the pulse.")]
        [Range(0f, 1f)] public float minAlpha = 0.1f;
        [Tooltip("Opacity at the bright end of the pulse.")]
        [Range(0f, 1f)] public float maxAlpha = 1f;

        static readonly int SweepDirDegreesId = Shader.PropertyToID("_SweepDirDegrees");
        static readonly int WavelengthUVId = Shader.PropertyToID("_WavelengthUV");
        static readonly int FrequencyId = Shader.PropertyToID("_Frequency");
        static readonly int MinAlphaId = Shader.PropertyToID("_MinAlpha");
        static readonly int MaxAlphaId = Shader.PropertyToID("_MaxAlpha");
        static readonly int PhaseId = Shader.PropertyToID("_Phase");

        Graphic graphic;
        Material instance;
        Material instanceSource;
        /// <summary>Accumulated wave phase in cycles, wrapped to [0, 1).</summary>
        float phase;

        public Material GetModifiedMaterial(Material baseMaterial)
        {
            if (!isActiveAndEnabled || sweepMaterial == null)
                return baseMaterial;

            // Prefer the incoming material when it already runs the sweep shader (e.g. a Mask's
            // stencil-configured wrapper, applied before this modifier) so its state is preserved;
            // otherwise substitute the shared sweep material.
            Material source = baseMaterial != null && baseMaterial.shader == sweepMaterial.shader
                ? baseMaterial
                : sweepMaterial;

            if (instance == null || instanceSource != source)
            {
                DestroyInstance();
                instance = new Material(source)
                {
                    name = source.name + " (SweepFill instance)",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                instanceSource = source;
            }

            instance.SetFloat(SweepDirDegreesId, sweepDirDegrees);
            instance.SetFloat(WavelengthUVId, wavelengthUV);
            // Play mode: the shader's _Time term is zeroed and Update drives _Phase instead.
            instance.SetFloat(FrequencyId, Application.isPlaying ? 0f : frequency);
            instance.SetFloat(PhaseId, phase);
            instance.SetFloat(MinAlphaId, minAlpha);
            instance.SetFloat(MaxAlphaId, maxAlpha);
            return instance;
        }

        void Update()
        {
            if (!Application.isPlaying || instance == null)
                return;
            phase = Mathf.Repeat(phase + Time.deltaTime * frequency, 1f);
            instance.SetFloat(PhaseId, phase);
        }

        void OnEnable()
        {
            phase = 0f; // deterministic wave start each time the variant shows
            SetMaterialDirty();
        }

        // The instance is deliberately kept across disables: variant switches and active-user
        // swaps toggle this GameObject constantly, and a disabled Graphic isn't rendered anyway —
        // destroying here would churn a native material alloc on every toggle.
        void OnDisable() => SetMaterialDirty();

        void OnDestroy() => DestroyInstance();

#if UNITY_EDITOR
        void OnValidate() => SetMaterialDirty();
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
