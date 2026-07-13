using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Kondo.Core;
using Kondo.Debugging;
using Kondo.Pointing;
using Kondo.UI;

namespace Kondo.EditorTools
{
    /// <summary>
    /// Builds the KondoStudioTour scene: camera, NuitrackScripts (AI on), cursor canvas,
    /// pointing system, and debug overlay. Idempotent — re-running replaces the
    /// previously built objects, so it doubles as a repair tool.
    /// </summary>
    public static class KondoSceneBuilder
    {
        const string ScenePath = "Assets/Scenes/KondoStudioTour.unity";
        const string NuitrackPrefabPath = "Assets/NuitrackSDK/Nuitrack/Prefabs/NuitrackScripts.prefab";
        const string CursorPrefabPath = "Assets/Kondo/Prefabs/PointerCursor.prefab";
        const string AnimatedCursorPrefabPath = "Assets/Kondo/Prefabs/PointerCursorAnimated.prefab";
        const string HotspotIconPrefabPath = "Assets/Kondo/Prefabs/HotspotIcon.prefab";
        // Legacy shared beckon prefab — deleted by the animated-cursor prefab upgrade.
        const string BeckonGraphicPrefabPath = "Assets/Kondo/Prefabs/BeckonGraphic.prefab";
        const string SweepShaderPath = "Assets/Kondo/Shaders/KondoUISweepFill.shader";
        const string SweepMaterialPath = "Assets/Kondo/Materials/KondoUISweepFill.mat";
        const string IconShadowShaderPath = "Assets/Kondo/Shaders/KondoUIIconShadow.shader";
        const string IconShadowMaterialPath = "Assets/Kondo/Materials/KondoUIIconShadow.mat";
        const string VenueSettingsPath = "Assets/Kondo/Settings/DefaultVenueSettings.asset";
        const string InteractionSettingsPath = "Assets/Kondo/Settings/DefaultInteractionSettings.asset";

        /// <summary>Load (or create once) the default per-install venue-measurements asset. Never overwrites an existing asset, so on-site tuning survives rebuilds.</summary>
        public static VenueSettings EnsureVenueSettings()
        {
            var venue = AssetDatabase.LoadAssetAtPath<VenueSettings>(VenueSettingsPath);
            if (venue != null)
                return venue;
            EnsureFolder("Assets/Kondo", "Settings");
            venue = ScriptableObject.CreateInstance<VenueSettings>();
            AssetDatabase.CreateAsset(venue, VenueSettingsPath);
            AssetDatabase.SaveAssets();
            return venue;
        }

        /// <summary>Load (or create once) the default project-wide interaction-behavior asset. Never overwrites an existing asset, so on-site tuning survives rebuilds.</summary>
        public static InteractionSettings EnsureInteractionSettings()
        {
            var settings = AssetDatabase.LoadAssetAtPath<InteractionSettings>(InteractionSettingsPath);
            if (settings != null)
                return settings;
            EnsureFolder("Assets/Kondo", "Settings");
            settings = ScriptableObject.CreateInstance<InteractionSettings>();
            AssetDatabase.CreateAsset(settings, InteractionSettingsPath);
            AssetDatabase.SaveAssets();
            return settings;
        }

        [MenuItem("Kondo/Build Studio Tour Scene")]
        public static void Build()
        {
            Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.name.StartsWith("[Kondo]") || root.name.StartsWith("NuitrackScripts"))
                    Object.DestroyImmediate(root);

            BuildCamera();
            BuildNuitrack();
            RectTransform cursorCanvas = BuildCanvas("[Kondo] CursorCanvas", 0);
            RectTransform debugCanvas = BuildCanvas("[Kondo] DebugCanvas", 100);
            Text statsText = BuildStatsText(debugCanvas);
            PointerCursorView cursorPrefab = EnsureCursorPrefab();
            PointerCursorView animatedCursorPrefab = EnsureAnimatedCursorPrefab();
            BuildPointingSystem(cursorCanvas, debugCanvas, cursorPrefab, animatedCursorPrefab, statsText);
            KondoSlideshowBuilder.BuildRig();
            EnsureHotspotIconPrefab(); // after BuildRig so the style asset exists to receive the reference

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[KondoSceneBuilder] Scene built and saved: " + ScenePath);
        }

        static void BuildCamera()
        {
            var go = new GameObject("[Kondo] Main Camera");
            go.tag = "MainCamera";
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = 0; // nothing in world space; UI is overlay
            go.AddComponent<AudioListener>();
            cam.GetUniversalAdditionalCameraData(); // force-add URP camera data
            go.transform.position = new Vector3(0f, 1.5f, 5f);
            go.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
        }

        static void BuildNuitrack()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(NuitrackPrefabPath);
            if (prefab == null)
            {
                Debug.LogError("[KondoSceneBuilder] NuitrackScripts prefab not found at " + NuitrackPrefabPath);
                return;
            }

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            var manager = instance.GetComponent<NuitrackManager>();
            var so = new SerializedObject(manager);
            // AI (CNN) skeleton tracking disabled: its async pose-estimation thread (libcnn-hpe
            // MeanShiftCubicClustersFinder) was hard-crashing the editor/player. The classic
            // skeletonizer covers our arm-pointing needs without that native code path.
            so.FindProperty("useNuitrackAi").boolValue = false;
            so.FindProperty("maxActiveUsers").intValue = 6;
            // Off-main-thread init: Nuitrack-recommended, reduces editor hard-crashes on (re)init
            // and bypasses the synchronous failStart crash-guard. See NuitrackFailStartReset.
            so.FindProperty("asyncInit").boolValue = true;
            // Floor plane (our sensor-pose source) only updates via the user tracker.
            so.FindProperty("userTrackerModuleOn").boolValue = true;
            so.FindProperty("skeletonTrackerModuleOn").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static RectTransform BuildCanvas(string name, int sortingOrder)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = KondoSlideshowBuilder.DesignResolution;
            scaler.matchWidthOrHeight = 0.5f;
            return (RectTransform)go.transform;
        }

        static Text BuildStatsText(RectTransform debugCanvas)
        {
            var go = new GameObject("StatsText", typeof(RectTransform), typeof(Text), typeof(Outline));
            var rect = (RectTransform)go.transform;
            rect.SetParent(debugCanvas, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(14f, -14f);
            rect.sizeDelta = new Vector2(1200f, 1000f);

            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 20;
            text.color = new Color(0.4f, 1f, 0.6f);
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            go.GetComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.8f);
            return text;
        }

        static PointerCursorView EnsureCursorPrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(CursorPrefabPath);
            if (existing != null)
                return existing.GetComponent<PointerCursorView>();

            EnsureFolder("Assets/Kondo", "Prefabs");

            Sprite knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");

            var root = new GameObject("PointerCursor", typeof(RectTransform), typeof(CanvasGroup), typeof(PointerCursorView));
            var rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.zero;
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.sizeDelta = new Vector2(80f, 80f);

            (RectTransform rect, Image image) MakeCircle(string name, float size)
            {
                var go = new GameObject(name, typeof(RectTransform), typeof(Image));
                var rect = (RectTransform)go.transform;
                rect.SetParent(root.transform, false);
                rect.sizeDelta = new Vector2(size, size);
                var image = go.GetComponent<Image>();
                image.sprite = knob;
                image.raycastTarget = false;
                return (rect, image);
            }

            (RectTransform ringRect, Image ringImage) = MakeCircle("Ring", 80f);
            (RectTransform dotRect, Image dotImage) = MakeCircle("Dot", 28f);

            var view = root.GetComponent<PointerCursorView>();
            view.ringRect = ringRect;
            view.ringImage = ringImage;
            view.dotRect = dotRect;
            view.dotImage = dotImage;
            view.canvasGroup = root.GetComponent<CanvasGroup>();

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, CursorPrefabPath);
            Object.DestroyImmediate(root);
            return prefab.GetComponent<PointerCursorView>();
        }

        /// <summary>
        /// (Re)build the animated cursor prefab to the current structure without a full scene
        /// rebuild: creates it if missing, upgrades an old beckon/fill-based prefab in place
        /// (preserving the root view + inactive dot), and leaves a current prefab untouched.
        /// The user assigns each variant's outline/fill sprites on the prefab afterwards.
        /// </summary>
        [MenuItem("Kondo/Upgrade Animated Cursor Prefab")]
        public static void UpgradeAnimatedCursorPrefabMenu() => EnsureAnimatedCursorPrefab();

        /// <summary>
        /// Build the animated cursor prefab: a <see cref="PointerCursorView"/> root with an
        /// <see cref="AnimatedCursorGraphic"/> child holding one variant group per
        /// <see cref="CursorKind"/> (outline + sweeping beckon fill + hard progress fill each).
        /// Idempotent: a prefab already carrying the variant graphic is returned untouched so
        /// authored sprites/tuning survive a rebuild; a pre-variant prefab is upgraded in place.
        /// </summary>
        static PointerCursorView EnsureAnimatedCursorPrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(AnimatedCursorPrefabPath);
            if (existing != null)
            {
                if (existing.GetComponentInChildren<AnimatedCursorGraphic>(true) != null)
                {
                    // Current structure — only top up variants for CursorKind values appended
                    // since the prefab was built (authored sprites/tuning stay untouched).
                    TopUpCursorVariants(AnimatedCursorPrefabPath, beckon: true);
                    return AssetDatabase.LoadAssetAtPath<GameObject>(AnimatedCursorPrefabPath).GetComponent<PointerCursorView>();
                }
                return UpgradeAnimatedCursorPrefab();
            }

            EnsureFolder("Assets/Kondo", "Prefabs");

            var root = new GameObject("PointerCursorAnimated",
                typeof(RectTransform), typeof(CanvasGroup), typeof(PointerCursorView));
            var rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.zero;
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.sizeDelta = new Vector2(80f, 80f);

            AddCursorGraphic(root);
            AddInactiveDot(root);

            var view = root.GetComponent<PointerCursorView>();
            view.canvasGroup = root.GetComponent<CanvasGroup>();

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, AnimatedCursorPrefabPath);
            Object.DestroyImmediate(root);
            Debug.Log("[KondoSceneBuilder] Animated cursor prefab created at " + AnimatedCursorPrefabPath +
                      " — assign each variant's outline/fill sprites on the CursorGraphic child.");
            return prefab.GetComponent<PointerCursorView>();
        }

        /// <summary>
        /// In-place upgrade of a pre-variant animated cursor prefab: strip the old BeckonGraphic /
        /// FillGraphic children (their component types are deleted, so they are matched by name),
        /// keep the root view + CanvasGroup + InactiveDot untouched, add the variant graphic, then
        /// delete the now-orphaned shared BeckonGraphic prefab asset.
        /// </summary>
        static PointerCursorView UpgradeAnimatedCursorPrefab()
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(AnimatedCursorPrefabPath);
            try
            {
                DestroyChildByName(contents.transform, "BeckonGraphic");
                DestroyChildByName(contents.transform, "FillGraphic");
                AddCursorGraphic(contents);
                PrefabUtility.SaveAsPrefabAsset(contents, AnimatedCursorPrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            // Only deletable after the nested instance above is gone from the saved prefab.
            AssetDatabase.DeleteAsset(BeckonGraphicPrefabPath);
            Debug.Log("[KondoSceneBuilder] Animated cursor prefab upgraded to the variant structure " +
                      "(root view + InactiveDot preserved; old beckon/fill children and the shared " +
                      "BeckonGraphic prefab removed). Assign each variant's outline/fill sprites on the CursorGraphic child.");
            return AssetDatabase.LoadAssetAtPath<GameObject>(AnimatedCursorPrefabPath).GetComponent<PointerCursorView>();
        }

        static void DestroyChildByName(Transform parent, string name)
        {
            Transform child = parent.Find(name);
            if (child != null)
                Object.DestroyImmediate(child.gameObject);
        }

        /// <summary>
        /// Append variant groups for any <see cref="CursorKind"/> values missing from the prefab's
        /// <see cref="AnimatedCursorGraphic"/> (enum values appended after it was built). Existing
        /// variants — and their authored sprites/tuning — are never touched; a fully current
        /// prefab is left unsaved. Serves both the animated cursor and the hotspot icon prefab
        /// (<paramref name="beckon"/> matches how their variants were originally built).
        /// </summary>
        static void TopUpCursorVariants(string prefabPath, bool beckon)
        {
            var kinds = (CursorKind[])System.Enum.GetValues(typeof(CursorKind));
            GameObject contents = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                var graphic = contents.GetComponentInChildren<AnimatedCursorGraphic>(true);
                if (graphic == null)
                    return;
                var variants = new System.Collections.Generic.List<AnimatedCursorGraphic.Variant>(
                    graphic.variants ?? new AnimatedCursorGraphic.Variant[0]);
                var missing = new System.Collections.Generic.List<CursorKind>();
                foreach (CursorKind kind in kinds)
                    if (variants.FindIndex(v => v != null && v.kind == kind) < 0)
                        missing.Add(kind);
                if (missing.Count == 0)
                    return;

                Material sweepMaterial = beckon ? EnsureSweepFillMaterial() : null;
                var rect = (RectTransform)graphic.transform;
                foreach (CursorKind kind in missing)
                    variants.Add(BuildCursorVariant(rect, kind, sweepMaterial, beckon));
                graphic.variants = variants.ToArray();
                PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
                Debug.Log($"[KondoSceneBuilder] {prefabPath}: added variant group(s) for " +
                          string.Join(", ", missing) + " — assign their outline/fill sprites on the prefab.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        /// <summary>
        /// Add the <see cref="AnimatedCursorGraphic"/> child with one variant group per
        /// <see cref="CursorKind"/>. Only the BeckonForward (neutral) variant starts visible.
        /// </summary>
        static void AddCursorGraphic(GameObject root)
        {
            Material sweepMaterial = EnsureSweepFillMaterial();

            var go = new GameObject("CursorGraphic", typeof(RectTransform), typeof(AnimatedCursorGraphic));
            var rect = (RectTransform)go.transform;
            rect.SetParent(root.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(80f, 80f);

            var kinds = (CursorKind[])System.Enum.GetValues(typeof(CursorKind));
            var variants = new AnimatedCursorGraphic.Variant[kinds.Length];
            for (int i = 0; i < kinds.Length; i++)
                variants[i] = BuildCursorVariant(rect, kinds[i], sweepMaterial);

            var graphic = go.GetComponent<AnimatedCursorGraphic>();
            graphic.kind = CursorKind.BeckonForward;
            graphic.variants = variants;
        }

        static AnimatedCursorGraphic.Variant BuildCursorVariant(RectTransform parent, CursorKind kind, Material sweepMaterial,
                                                                bool beckon = true)
        {
            var go = new GameObject(kind.ToString(), typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            // Per-variant defaults — which way the hard progress fill grows and which way the
            // beckon waves travel — all re-tunable on the prefab afterwards. Investigate's long
            // wavelength turns its sweep into a whole-sprite pulse.
            (Image.FillMethod fillMethod, int fillOrigin, float sweepDeg, float wavelength) = kind switch
            {
                CursorKind.NavLeft => (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Right, 180f, 0.5f),
                CursorKind.NavRight => (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Left, 0f, 0.5f),
                CursorKind.Backup => (Image.FillMethod.Vertical, (int)Image.OriginVertical.Top, 270f, 0.5f),
                CursorKind.Investigate => (Image.FillMethod.Vertical, (int)Image.OriginVertical.Bottom, 90f, 10f),
                CursorKind.ArrowLeft => (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Right, 180f, 0.5f),
                CursorKind.ArrowRight => (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Left, 0f, 0.5f),
                CursorKind.Dot => (Image.FillMethod.Radial360, (int)Image.Origin360.Bottom, 90f, 0.5f),
                _ => (Image.FillMethod.Vertical, (int)Image.OriginVertical.Bottom, 90f, 0.5f), // BeckonForward, NavUp, ArrowUp
            };

            // Back → front: hard progress fill, outline stroke, then the sweeping beckon fill
            // (skipped for the beckon-less hotspot icon; AnimatedCursorGraphic null-checks it).
            Image progressFill = MakeStretchImage("ProgressFill", rect);
            progressFill.type = Image.Type.Filled;
            progressFill.fillMethod = fillMethod;
            progressFill.fillOrigin = fillOrigin;
            progressFill.fillAmount = 0f;

            Image outline = MakeStretchImage("Outline", rect);

            SweepFillGraphic beckonFill = null;
            if (beckon)
            {
                Image beckonImage = MakeStretchImage("BeckonFill", rect);
                beckonImage.material = sweepMaterial;
                beckonFill = beckonImage.gameObject.AddComponent<SweepFillGraphic>();
                beckonFill.sweepMaterial = sweepMaterial;
                beckonFill.sweepDirDegrees = sweepDeg;
                beckonFill.wavelengthUV = wavelength;
            }

            go.SetActive(kind == CursorKind.BeckonForward);

            return new AnimatedCursorGraphic.Variant
            {
                kind = kind,
                root = go,
                outline = outline,
                beckonFill = beckonFill,
                progressFill = progressFill,
            };
        }

        /// <summary>
        /// (Re)build the hotspot hover-point icon prefab without a full scene rebuild: creates it
        /// if missing (one beckon-less variant per <see cref="CursorKind"/> — outline + progress
        /// fill only — with the six original kinds' sprites copied from the animated cursor prefab
        /// and Dot defaulting to the built-in Knob circle; ArrowLeft/Right/Up render as plain
        /// squares until their sprites are authored), tops up variants for newly appended kinds on
        /// an existing prefab (authored sprites untouched), and wires the prefab into the default
        /// slideshow style's Hotspot Icons block if that slot is empty.
        /// </summary>
        [MenuItem("Kondo/Upgrade Hotspot Icon Prefab")]
        public static void EnsureHotspotIconPrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(HotspotIconPrefabPath);
            if (existing != null)
            {
                TopUpCursorVariants(HotspotIconPrefabPath, beckon: false);
            }
            else
            {
                EnsureFolder("Assets/Kondo", "Prefabs");

                var root = new GameObject("HotspotIcon",
                    typeof(RectTransform), typeof(CanvasGroup), typeof(Kondo.Slideshow.HotspotIconView));
                var rootRect = (RectTransform)root.transform;
                rootRect.anchorMin = rootRect.anchorMax = new Vector2(0.5f, 0.5f);
                rootRect.pivot = new Vector2(0.5f, 0.5f);
                rootRect.sizeDelta = new Vector2(96f, 96f);

                var group = root.GetComponent<CanvasGroup>();
                group.alpha = 0f;             // fades in from the first tick
                group.ignoreParentGroups = true; // the owning hotspot's highlight alpha must not dim the icon
                group.blocksRaycasts = false;
                group.interactable = false;

                var graphicGo = new GameObject("IconGraphic", typeof(RectTransform), typeof(AnimatedCursorGraphic));
                var graphicRect = (RectTransform)graphicGo.transform;
                graphicRect.SetParent(root.transform, false);
                graphicRect.anchorMin = Vector2.zero;
                graphicRect.anchorMax = Vector2.one;
                graphicRect.offsetMin = Vector2.zero;
                graphicRect.offsetMax = Vector2.zero;

                var kinds = (CursorKind[])System.Enum.GetValues(typeof(CursorKind));
                var variants = new AnimatedCursorGraphic.Variant[kinds.Length];
                for (int i = 0; i < kinds.Length; i++)
                    variants[i] = BuildCursorVariant(graphicRect, kinds[i], null, beckon: false);

                var graphic = graphicGo.GetComponent<AnimatedCursorGraphic>();
                graphic.kind = CursorKind.Dot; // the icon's default kind (SlideHotspot.iconKind)
                graphic.variants = variants;
                foreach (AnimatedCursorGraphic.Variant v in variants)
                    if (v != null && v.root != null)
                        v.root.SetActive(v.kind == graphic.kind); // preview the default kind in the saved prefab
                CopyIconVariantSprites(variants);

                var view = root.GetComponent<Kondo.Slideshow.HotspotIconView>();
                view.group = group;
                view.graphic = graphic;

                PrefabUtility.SaveAsPrefabAsset(root, HotspotIconPrefabPath);
                Object.DestroyImmediate(root);
                Debug.Log("[KondoSceneBuilder] Hotspot icon prefab created at " + HotspotIconPrefabPath +
                          " — author the ArrowLeft/ArrowRight/ArrowUp variant sprites on the IconGraphic child.");
            }

            EnsureIconShadows();
            WireIconPrefabIntoStyle();
        }

        /// <summary>
        /// Add a soft drop-shadow layer (Kondo/UI/IconShadow) behind each hotspot-icon variant
        /// that lacks one. Separate pass from the variant top-up so it also retrofits fully
        /// current prefabs; variants that already have their shadow — and its tuning — are never
        /// touched. Hotspot icons only; the animated cursor prefab keeps shadow == null.
        /// </summary>
        static void EnsureIconShadows()
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(HotspotIconPrefabPath);
            try
            {
                var graphic = contents.GetComponentInChildren<AnimatedCursorGraphic>(true);
                if (graphic == null || graphic.variants == null)
                    return;

                var added = new System.Collections.Generic.List<CursorKind>();
                foreach (AnimatedCursorGraphic.Variant v in graphic.variants)
                {
                    if (v == null || v.root == null || v.shadow != null)
                        continue;
                    var go = new GameObject("Shadow",
                        typeof(RectTransform), typeof(Image), typeof(IconShadowGraphic));
                    go.transform.SetParent(v.root.transform, false);
                    go.transform.SetAsFirstSibling(); // behind ProgressFill and Outline
                    var image = go.GetComponent<Image>();
                    if (v.fillSprite != null)
                        image.sprite = v.fillSprite;
                    image.raycastTarget = false;
                    var shadow = go.GetComponent<IconShadowGraphic>();
                    shadow.shadowMaterial = EnsureIconShadowMaterial();
                    shadow.Apply(); // bake rect + color so the saved prefab previews immediately
                    v.shadow = image;
                    added.Add(v.kind);
                }
                if (added.Count == 0)
                    return;

                PrefabUtility.SaveAsPrefabAsset(contents, HotspotIconPrefabPath);
                Debug.Log($"[KondoSceneBuilder] {HotspotIconPrefabPath}: added drop-shadow layer(s) for " +
                          string.Join(", ", added) + ".");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        /// <summary>
        /// Seed the freshly built icon variants: the six original kinds copy the sprites authored
        /// on the animated cursor prefab (the icon is its beckon-less cousin); Dot gets the
        /// built-in Knob circle so the default icon works out of the box.
        /// </summary>
        static void CopyIconVariantSprites(AnimatedCursorGraphic.Variant[] variants)
        {
            var cursorPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(AnimatedCursorPrefabPath);
            var source = cursorPrefab != null ? cursorPrefab.GetComponentInChildren<AnimatedCursorGraphic>(true) : null;
            Sprite knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
            foreach (AnimatedCursorGraphic.Variant v in variants)
            {
                if (v == null)
                    continue;
                if (v.kind == CursorKind.Dot)
                {
                    v.outlineSprite = knob;
                    v.fillSprite = knob;
                }
                else if (source != null && source.variants != null)
                {
                    foreach (AnimatedCursorGraphic.Variant sv in source.variants)
                    {
                        if (sv == null || sv.kind != v.kind)
                            continue;
                        v.outlineSprite = sv.outlineSprite;
                        v.fillSprite = sv.fillSprite;
                        break;
                    }
                }
                // Push onto the images too so the prefab previews without waiting for OnEnable.
                if (v.outline != null && v.outlineSprite != null)
                    v.outline.sprite = v.outlineSprite;
                if (v.progressFill != null && v.fillSprite != null)
                    v.progressFill.sprite = v.fillSprite;
            }
        }

        /// <summary>Fill the default style's empty Hotspot Icons prefab slot (never overwrites an authored one).</summary>
        static void WireIconPrefabIntoStyle()
        {
            var style = AssetDatabase.LoadAssetAtPath<Kondo.Slideshow.SlideshowStyle>(KondoSlideshowBuilder.StylePath);
            if (style == null || style.hotspotIconPrefab != null)
                return;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HotspotIconPrefabPath);
            var view = prefab != null ? prefab.GetComponent<Kondo.Slideshow.HotspotIconView>() : null;
            if (view == null)
                return;
            style.hotspotIconPrefab = view;
            EditorUtility.SetDirty(style);
            AssetDatabase.SaveAssets();
            Debug.Log("[KondoSceneBuilder] Assigned the hotspot icon prefab on " + KondoSlideshowBuilder.StylePath + ".");
        }

        /// <summary>Inactive fallback: a plain dot shown only when this cursor is not the active user.</summary>
        static void AddInactiveDot(GameObject root)
        {
            Sprite knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
            var dotGo = new GameObject("InactiveDot", typeof(RectTransform), typeof(Image));
            var dotRect = (RectTransform)dotGo.transform;
            dotRect.SetParent(root.transform, false);
            dotRect.sizeDelta = new Vector2(28f, 28f);
            dotRect.anchoredPosition = Vector2.zero;
            var dotImage = dotGo.GetComponent<Image>();
            dotImage.sprite = knob;
            dotImage.raycastTarget = false;

            var view = root.GetComponent<PointerCursorView>();
            view.inactiveDotRect = dotRect;
            view.inactiveDotImage = dotImage;
        }

        /// <summary>
        /// Load (or create once) the shared sweep-fill material. The prefab's serialized reference
        /// to this material is what keeps the sweep shader included in player builds.
        /// </summary>
        static Material EnsureSweepFillMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(SweepMaterialPath);
            if (existing != null)
                return existing;

            var shader = AssetDatabase.LoadAssetAtPath<Shader>(SweepShaderPath);
            if (shader == null)
            {
                Debug.LogError("[KondoSceneBuilder] Sweep shader not found at " + SweepShaderPath +
                               " — the beckon fills will render with the default UI material until it exists.");
                return null;
            }

            EnsureFolder("Assets/Kondo", "Materials");
            var material = new Material(shader) { name = "KondoUISweepFill" };
            AssetDatabase.CreateAsset(material, SweepMaterialPath);
            AssetDatabase.SaveAssets();
            return material;
        }

        /// <summary>
        /// Load (or create once) the shared icon-shadow material. The prefab's serialized
        /// reference to this material is what keeps the shadow shader included in player builds.
        /// </summary>
        static Material EnsureIconShadowMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(IconShadowMaterialPath);
            if (existing != null)
                return existing;

            var shader = AssetDatabase.LoadAssetAtPath<Shader>(IconShadowShaderPath);
            if (shader == null)
            {
                Debug.LogError("[KondoSceneBuilder] Icon-shadow shader not found at " + IconShadowShaderPath +
                               " — the icon shadows will render with the default UI material until it exists.");
                return null;
            }

            EnsureFolder("Assets/Kondo", "Materials");
            var material = new Material(shader) { name = "KondoUIIconShadow" };
            AssetDatabase.CreateAsset(material, IconShadowMaterialPath);
            AssetDatabase.SaveAssets();
            return material;
        }

        /// <summary>A full-stretch, non-raycast UI Image child (sprite unassigned).</summary>
        static Image MakeStretchImage(string name, RectTransform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            var image = go.GetComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        static void BuildPointingSystem(RectTransform cursorCanvas, RectTransform debugCanvas, PointerCursorView cursorPrefab, PointerCursorView animatedCursorPrefab, Text statsText)
        {
            var go = new GameObject("[Kondo] PointingSystem");
            var calibrator = go.AddComponent<SensorPoseCalibrator>();
            var screen = go.AddComponent<ProjectionScreen>();
            var manager = go.AddComponent<UserPointerManager>();
            var floorButtons = go.AddComponent<FloorButtonTracker>();
            var debug = go.AddComponent<DebugVisualizer>();
            var recorder = go.AddComponent<AimCsvRecorder>();
            var nuitrackRecorder = go.AddComponent<Kondo.Recording.NuitrackRecorder>();
            var recordingPlayer = go.AddComponent<Kondo.Recording.NuitrackRecordingPlayer>();

            // All tunables live on the shared settings assets (never overwritten by a rebuild),
            // so a rebuild only re-wires references and cannot reset on-site tuned values.
            VenueSettings venue = EnsureVenueSettings();
            InteractionSettings settings = EnsureInteractionSettings();

            calibrator.venue = venue;

            screen.calibrator = calibrator;
            screen.venue = venue;

            manager.calibrator = calibrator;
            manager.screen = screen;
            manager.cursorCanvas = cursorCanvas;
            manager.cursorPrefab = cursorPrefab;
            manager.animatedCursorPrefab = animatedCursorPrefab;
            manager.settings = settings;
            manager.venue = venue;

            floorButtons.pointerManager = manager;
            floorButtons.settings = settings;

            debug.calibrator = calibrator;
            debug.screen = screen;
            debug.pointerManager = manager;
            debug.statsText = statsText;
            debug.settings = settings;

            recorder.pointerManager = manager;
            recorder.settings = settings;

            nuitrackRecorder.calibrator = calibrator;
            nuitrackRecorder.pointerManager = manager;
            nuitrackRecorder.settings = settings;

            recordingPlayer.calibrator = calibrator;
            recordingPlayer.settings = settings;
            manager.recordingPlayer = recordingPlayer;

            BuildSkeletonOverlay(debugCanvas, calibrator, screen, manager);
        }

        /// <summary>
        /// Add/replace the on-screen skeleton + box debug overlay (F2 toggle) on the debug
        /// canvas. Idempotent. Exposed as a menu item so it can be dropped into an already
        /// tuned scene without rebuilding (which would reset on-site pointing values).
        /// </summary>
        [MenuItem("Kondo/Add Skeleton Debug Overlay")]
        public static void AddSkeletonDebugOverlay()
        {
            var manager = Object.FindFirstObjectByType<UserPointerManager>();
            var calibrator = Object.FindFirstObjectByType<SensorPoseCalibrator>();
            var screen = Object.FindFirstObjectByType<ProjectionScreen>();
            var debugCanvasGo = GameObject.Find("[Kondo] DebugCanvas");
            if (manager == null || calibrator == null || screen == null || debugCanvasGo == null)
            {
                Debug.LogError("[KondoSceneBuilder] Could not find the pointing system or [Kondo] DebugCanvas in the open scene. " +
                               "Open the studio tour scene first (or run 'Build Studio Tour Scene' for a fresh one).");
                return;
            }

            BuildSkeletonOverlay((RectTransform)debugCanvasGo.transform, calibrator, screen, manager);
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Debug.Log("[KondoSceneBuilder] Skeleton debug overlay added to [Kondo] DebugCanvas — press F2 at runtime to toggle it.");
        }

        /// <summary>
        /// Add/replace the FloorButtonTracker on the pointing system of the open scene, wire it
        /// to the slideshow controller, and switch the controller to the FloorButtons interaction
        /// model — without a full scene rebuild (which would reset on-site tuned pointing values,
        /// same rationale as Add Skeleton Debug Overlay). Idempotent; keeps an existing tracker's
        /// tuned pad config if one is already present.
        /// </summary>
        [MenuItem("Kondo/Enable Floor Buttons")]
        public static void EnableFloorButtons()
        {
            var manager = Object.FindFirstObjectByType<UserPointerManager>();
            var controller = Object.FindFirstObjectByType<Kondo.Slideshow.SlideshowController>();
            if (manager == null || controller == null)
            {
                Debug.LogError("[KondoSceneBuilder] Could not find the pointing system / slideshow controller in the open scene. " +
                               "Open the studio tour scene first (or run 'Build Studio Tour Scene' for a fresh one).");
                return;
            }

            InteractionSettings settings = EnsureInteractionSettings();

            var tracker = Object.FindFirstObjectByType<FloorButtonTracker>();
            if (tracker == null)
                tracker = manager.gameObject.AddComponent<FloorButtonTracker>();
            tracker.pointerManager = manager;
            tracker.settings = settings;

            controller.floorButtons = tracker;
            if (controller.settings == null)
                controller.settings = settings;

            // The interaction model lives on the shared settings asset now: this switch is
            // PROJECT-WIDE (every scene pointing at this asset), not per-scene.
            Undo.RecordObject(controller.settings, "Switch to FloorButtons interaction model");
            controller.settings.interactionModel = Kondo.Slideshow.InteractionModel.FloorButtons;
            EditorUtility.SetDirty(controller.settings);
            AssetDatabase.SaveAssetIfDirty(controller.settings);

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Debug.Log($"[KondoSceneBuilder] FloorButtonTracker wired and '{controller.settings.name}' switched to the FloorButtons model " +
                      "(project-wide: affects every scene using that interaction settings asset). " +
                      "Tune the pad layout in the asset's Floor Buttons block (pads follow the Select Z line and the venue's room-X calibration by default). " +
                      "Dev keys 1-5 simulate standing on a pad when no body is tracked.");
        }

        /// <summary>
        /// Wire the screensaver sleep/wake targets on the slideshow controller of the open scene and
        /// point the start slide at the screensaver, so the kiosk boots asleep — without a full
        /// rebuild (which would reset on-site tuned values, same rationale as Enable Floor Buttons).
        /// Idempotent: only fills empty targets, so re-running never overwrites tuned transition
        /// kinds/durations. Expects an in-scene Slide instance whose name starts with "Screensaver".
        /// </summary>
        [MenuItem("Kondo/Enable Screensaver")]
        public static void EnableScreensaver()
        {
            var controller = Object.FindFirstObjectByType<Kondo.Slideshow.SlideshowController>();
            if (controller == null)
            {
                Debug.LogError("[KondoSceneBuilder] Could not find the slideshow controller in the open scene. " +
                               "Open the studio tour scene first (or run 'Build Studio Tour Scene' for a fresh one).");
                return;
            }

            Kondo.Slideshow.Slide screensaver = null;
            foreach (var slide in Object.FindObjectsByType<Kondo.Slideshow.Slide>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (slide.name.StartsWith("Screensaver"))
                {
                    screensaver = slide;
                    break;
                }
            }
            if (screensaver == null)
            {
                Debug.LogError("[KondoSceneBuilder] No in-scene Slide named 'Screensaver…' found. Create one via 'Kondo/New Slide Prefab' " +
                               "(background kind VideoLoop, no hotspots, no auto-advance), drop an instance named 'Screensaver' into the scene, and re-run.");
                return;
            }

            // Capture before re-pointing the start slide: waking defaults to wherever the show used to start.
            Kondo.Slideshow.Slide previousStart = controller.startSlidePrefab;

            controller.sleepTarget ??= new Kondo.Slideshow.SlideTransitionTarget();
            if (controller.sleepTarget.targetSlide == null)
            {
                controller.sleepTarget.targetSlide = screensaver;
                controller.sleepTarget.kind = Kondo.Slideshow.TransitionKind.Crossfade;
            }
            controller.wakeTarget ??= new Kondo.Slideshow.SlideTransitionTarget();
            if (controller.wakeTarget.targetSlide == null)
            {
                if (previousStart != null && previousStart != screensaver)
                {
                    controller.wakeTarget.targetSlide = previousStart;
                    controller.wakeTarget.kind = Kondo.Slideshow.TransitionKind.Crossfade;
                }
                else
                {
                    Debug.LogWarning("[KondoSceneBuilder] Could not infer a wake target (the start slide is missing or already the screensaver) — " +
                                     "assign the controller's wakeTarget slide manually.", controller);
                }
            }
            controller.startSlidePrefab = screensaver; // the controller infers boot-asleep from this

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Debug.Log($"[KondoSceneBuilder] Screensaver wired: boots asleep on '{screensaver.name}', wakes to " +
                      $"'{(controller.wakeTarget.targetSlide != null ? controller.wakeTarget.targetSlide.name : "<unassigned>")}'. " +
                      "The inactivity timeout (sleepTimeoutSeconds) lives on the slideshow style asset; the wake triggers are toggles on the interaction settings asset.");
        }

        static void BuildSkeletonOverlay(RectTransform debugCanvas, SensorPoseCalibrator calibrator, ProjectionScreen screen, UserPointerManager manager)
        {
            Transform existing = debugCanvas.Find("SkeletonOverlay");
            if (existing != null)
                Object.DestroyImmediate(existing.gameObject);

            var overlayGo = new GameObject("SkeletonOverlay", typeof(RectTransform), typeof(SkeletonDebugOverlay));
            var overlayRect = (RectTransform)overlayGo.transform;
            overlayRect.SetParent(debugCanvas, false);
            overlayRect.anchorMin = Vector2.zero;
            overlayRect.anchorMax = Vector2.one;
            overlayRect.offsetMin = Vector2.zero;
            overlayRect.offsetMax = Vector2.zero;
            var overlay = overlayGo.GetComponent<SkeletonDebugOverlay>();
            overlay.calibrator = calibrator;
            overlay.screen = screen;
            overlay.pointerManager = manager;
            overlay.container = overlayRect;
        }

        static void EnsureFolder(string parent, string child)
        {
            if (!AssetDatabase.IsValidFolder(parent))
            {
                int slash = parent.LastIndexOf('/');
                EnsureFolder(parent.Substring(0, slash), parent.Substring(slash + 1));
            }
            if (!AssetDatabase.IsValidFolder($"{parent}/{child}"))
                AssetDatabase.CreateFolder(parent, child);
        }
    }

    /// <summary>
    /// Points every settings-consuming component in the open scene at a chosen
    /// <see cref="InteractionSettings"/> asset in one action — how a scene is flipped to an
    /// alternate preset (mouse-override debug, recording playback, …) without dragging the
    /// asset onto each component individually.
    /// </summary>
    public class AssignInteractionSettingsWizard : ScriptableWizard
    {
        public InteractionSettings settings;

        [MenuItem("Kondo/Assign Interaction Settings To Scene…")]
        static void Open()
        {
            var wizard = DisplayWizard<AssignInteractionSettingsWizard>("Assign Interaction Settings", "Assign");
            wizard.settings = KondoSceneBuilder.EnsureInteractionSettings();
        }

        void OnWizardCreate()
        {
            if (settings == null)
            {
                Debug.LogError("[KondoSceneBuilder] No InteractionSettings asset chosen — nothing assigned.");
                return;
            }

            int count = 0;
            void Assign<T>(System.Action<T> setter) where T : Component
            {
                foreach (T component in Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    Undo.RecordObject(component, "Assign interaction settings");
                    setter(component);
                    EditorUtility.SetDirty(component);
                    count++;
                }
            }

            Assign<UserPointerManager>(c => c.settings = settings);
            Assign<FloorButtonTracker>(c => c.settings = settings);
            Assign<DebugVisualizer>(c => c.settings = settings);
            Assign<AimCsvRecorder>(c => c.settings = settings);
            Assign<Kondo.Recording.NuitrackRecorder>(c => c.settings = settings);
            Assign<Kondo.Recording.NuitrackRecordingPlayer>(c => c.settings = settings);
            Assign<Kondo.Slideshow.SlideshowController>(c => c.settings = settings);

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Debug.Log($"[KondoSceneBuilder] '{settings.name}' assigned to {count} component(s) in the open scene.");
        }
    }
}
