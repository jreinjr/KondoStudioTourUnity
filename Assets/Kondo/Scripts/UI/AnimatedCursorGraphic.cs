using System;
using UnityEngine;
using UnityEngine.UI;
using Kondo.Pointing;

namespace Kondo.UI
{
    /// <summary>
    /// The animated cursor's visual: one authored variant per <see cref="CursorKind"/>, each a
    /// static outline + a shader-driven "beckon" fill (<see cref="SweepFillGraphic"/>, sweep
    /// direction per variant) + a hard-edge progress fill (Filled Image, fill direction per
    /// variant) that tracks the approach proximity. Exactly one variant is visible at a time,
    /// selected by <see cref="kind"/> — flip it on the prefab for an edit-mode preview; at
    /// runtime <see cref="PointerCursorView"/> drives it from the hovered hotspot's kind, or
    /// Backup while an overlay / auto-advance hold wants the user to step back.
    /// </summary>
    public class AnimatedCursorGraphic : MonoBehaviour
    {
        [Serializable]
        public class Variant
        {
            public CursorKind kind;
            [Tooltip("Root of this variant's graphics; activated when the variant is selected.")]
            public GameObject root;
            [Tooltip("Static outline stroke.")]
            public Image outline;
            [Tooltip("The sweeping beckon fill (direction/speed live on the component).")]
            public SweepFillGraphic beckonFill;
            [Tooltip("Hard-edge linear fill (Filled Image); its fillAmount tracks the approach (or back-out) progress.")]
            public Image progressFill;
            [Tooltip("Soft drop shadow behind the variant (hotspot icons only; null on the pointer cursor).")]
            public Image shadow;

            [Header("Sprites (the fill sprite serves both fill images)")]
            public Sprite outlineSprite;
            public Sprite fillSprite;
        }

        [Tooltip("Which variant is visible. Set on the prefab to preview; driven at runtime from the hovered hotspot.")]
        public CursorKind kind = CursorKind.BeckonForward;

        [Tooltip("One entry per CursorKind (wired by the scene builder).")]
        public Variant[] variants;

        /// <summary>The variant currently matching <see cref="kind"/> (maintained by ApplyKind).</summary>
        Variant activeVariant;

        // Global "step back to exit" state, set by the slideshow (overlay showing / auto-advance
        // hold) without holding references to the dynamically-spawned cursors. While true, every
        // cursor shows the Backup variant filling on back-out progress instead of approach.
        static bool s_backupMode;

        /// <summary>Switch every cursor to the Backup variant (step back to exit). Global — affects all cursors.</summary>
        public static void SetBackupMode(bool backup) => s_backupMode = backup;

        /// <summary>True while an Overlay / auto-advance hold wants the user to step back.</summary>
        public static bool BackupMode => s_backupMode;

        // Statics survive play-sessions when domain reload is disabled; reset explicitly.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_backupMode = false;

        void OnEnable()
        {
            ApplyKind();
            ApplySprites();
        }

        /// <summary>Select the visible variant.</summary>
        public void SetKind(CursorKind newKind)
        {
            kind = newKind;
            ApplyKind();
        }

        /// <summary>Progress 0..1 of the hard-edge fill: approach proximity, or back-out progress in backup mode.</summary>
        public void SetProgress01(float t01)
        {
            // Only the visible variant needs the value; SetKind runs first each frame, and a
            // freshly shown variant gets a fresh write before it renders.
            if (activeVariant != null && activeVariant.progressFill != null)
                activeVariant.progressFill.fillAmount = Mathf.Clamp01(t01);
        }

        void ApplyKind()
        {
            activeVariant = null;
            if (variants == null)
                return;
            for (int i = 0; i < variants.Length; i++)
            {
                Variant v = variants[i];
                if (v == null || v.root == null)
                    continue;
                bool on = v.kind == kind;
                if (on)
                    activeVariant = v;
                if (v.root.activeSelf != on)
                    v.root.SetActive(on);
            }
        }

        /// <summary>Push the authored per-variant sprites onto the images and enforce their config.</summary>
        void ApplySprites()
        {
            if (variants == null)
                return;
            foreach (Variant v in variants)
            {
                if (v == null)
                    continue;
                if (v.outline != null)
                {
                    if (v.outlineSprite != null)
                        v.outline.sprite = v.outlineSprite;
                    v.outline.raycastTarget = false;
                }
                if (v.beckonFill != null && v.beckonFill.TryGetComponent(out Image beckonImage))
                {
                    if (v.fillSprite != null)
                        beckonImage.sprite = v.fillSprite;
                    beckonImage.raycastTarget = false;
                }
                if (v.progressFill != null)
                {
                    if (v.fillSprite != null)
                        v.progressFill.sprite = v.fillSprite;
                    v.progressFill.type = Image.Type.Filled; // fillMethod/fillOrigin stay authored
                    v.progressFill.raycastTarget = false;
                }
                if (v.shadow != null)
                {
                    if (v.fillSprite != null)
                        v.shadow.sprite = v.fillSprite; // shadow silhouette = the solid fill sprite
                    v.shadow.type = Image.Type.Simple;  // never Filled — progress must not wipe the shadow
                    v.shadow.raycastTarget = false;
                }
            }
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            // SetActive is not allowed inside OnValidate; defer so flipping `kind` previews live.
            UnityEditor.EditorApplication.delayCall += () =>
            {
                // Skip persistent objects: OnValidate also fires on the prefab ASSET (import,
                // inspection), and mutating that outside the prefab-editing flow could get baked
                // by an unrelated save. The prefab stage and scene instances are not persistent.
                if (this == null || UnityEditor.EditorUtility.IsPersistent(this))
                    return;
                ApplyKind();
                ApplySprites();
            };
        }
#endif
    }
}
