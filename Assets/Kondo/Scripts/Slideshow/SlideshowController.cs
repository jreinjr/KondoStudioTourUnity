using System.Collections;
using System.Collections.Generic;
using Kondo.Pointing;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kondo.Slideshow
{
    public enum SlideshowState
    {
        Idle,
        AwaitingVideo,
        FadingOut,
        PlayingVideo,
        FadingIn,
        BlackingOut,
        BlackHold,
        BlackingIn,
        Crossfading,
        OverlayShowing,
    }

    /// <summary>
    /// How close the active user stands, gating hotspot interaction. None = too far (no
    /// highlight); Hover = close enough to highlight the aimed hotspot (no dwell/fire);
    /// Select = close enough to dwell and activate. Ordered None &lt; Hover &lt; Select.
    /// </summary>
    public enum InteractionZone
    {
        None,
        Hover,
        Select,
    }

    /// <summary>
    /// How the tracked body drives hotspot interaction. DepthZones = the original three
    /// threshold lines (approach highlights the aimed hotspot, crossing the Select line
    /// dwell-fires it). FloorButtons = five bounded floor pads mapped 1:1 by index to the
    /// slide's hotspots; stepping onto a pad (after having been off it) and settling fires
    /// its hotspot. Both keep the back-out line as cancel/back.
    /// </summary>
    public enum InteractionModel
    {
        DepthZones,
        FloorButtons,
    }

    /// <summary>
    /// Drives the show: hover/dwell and auto-advance while Idle, then one of two
    /// transition paths — seamless video (fade out over the pre-paused first frame,
    /// play, fade the next slide in over the held last frame) or fade-through-black.
    /// Slides are prefabs instantiated into the slide canvas; the graph is whatever
    /// is reachable from the start slide.
    /// </summary>
    public class SlideshowController : MonoBehaviour
    {
        public SlideshowStyle style;
        [Tooltip("Project-wide interaction behavior (interaction model, hotspot selection, wake triggers). Those switches live on this shared asset; only scene references and the sleep/wake slide targets stay on the controller.")]
        public Kondo.Core.InteractionSettings settings;
        [Tooltip("In-scene Slide instance the show starts on (must be a scene reference, NOT a prefab asset — " +
                 "the graph uses in-scene hotspot/auto-advance targets). The show drives the actual scene instances.")]
        public Slide startSlidePrefab;
        public RectTransform slideCanvas;
        [Tooltip("Full-screen black overlay used by fade-through-black transitions.")]
        public CanvasGroup blackout;
        public SlideshowPointerProvider pointers;
        public TransitionVideoPlayer video;

        public InteractionModel interactionModel => settings != null ? settings.interactionModel : InteractionModel.DepthZones;
        public HotspotSelectionMode hotspotMode => settings != null ? settings.hotspotMode : HotspotSelectionMode.InImage;
        public bool useHotspotExtents => settings != null && settings.useHotspotExtents;

        [Header("Interaction Model")]
        [Tooltip("Floor-pad occupancy tracker (required for the FloorButtons model).")]
        public FloorButtonTracker floorButtons;

        [Header("Hotspot Selection")]
        [Tooltip("Bottom-row selection UI (required for the BottomRow mode).")]
        public HotspotRowView hotspotRow;

        [Header("Helper Text")]
        [Tooltip("Instructional line shown above the hotspot row (coaches the visitor to stand / step forward / proceed).")]
        public SlideshowHelperText helperText;

        [Header("Minimap")]
        [Tooltip("Floor-plan graphic highlighting the current slide's room. Updated only when a slide settles into Idle (same-room transitions show no change); hidden while asleep, during overlays, and on slides with room = None.")]
        public MinimapView minimap;

        [Header("Screensaver (sleep / wake)")]
        [Tooltip("Where sleeping goes (the screensaver slide, an in-scene instance) and how. Sleep is global — every slide sleeps to this same target after the style's sleepTimeoutSeconds of no engagement. Leave the target slide empty to disable sleeping.")]
        public SlideTransitionTarget sleepTarget = new SlideTransitionTarget { kind = TransitionKind.Crossfade };
        [Tooltip("Where waking goes (typically the first content slide) and how. Fires when a wake trigger (on the interaction settings asset) is met while the screensaver is showing.")]
        public SlideTransitionTarget wakeTarget = new SlideTransitionTarget { kind = TransitionKind.Crossfade };

        public bool wakeOnHoverZone => settings == null || settings.wakeOnHoverZone;
        public bool wakeOnSelectZone => settings == null || settings.wakeOnSelectZone;
        public bool wakeOnButtonPress => settings == null || settings.wakeOnButtonPress;
        public bool wakeOnButtonHover => settings == null || settings.wakeOnButtonHover;

        // Dev fallback when no tracked user supplies depth (e.g. the Editor): arrow keys
        // cycle this simulated zone None→Hover→Select. Ignored once a real body is present.
        InteractionZone devZone = InteractionZone.None;

        Slide currentSlide;
        SlideTransitionTarget pendingTarget;
        SlideHotspot pendingFromHotspot; // hotspot that fired pendingTarget (null for auto-advance/sleep/wake); drives the departing zoom on fade transitions
        SlideshowState state;
        float idleEnteredTime; // when the current slide became interactive (TimedDebounce guard)
        float overlayOpenTime; // when the running overlay opened; base of its backoutMinSeconds window (back-out gate + cursor suppression)
        bool autoBackoutEngaged; // the active user has been within the back-out line since this idle began
        bool depthRearmPending; // DepthZones step-off rearm: latched on slide entry, held until the active user is seen back past the back-out line (or nothing supplies a real body)
        bool asleep; // showing the screensaver: Idle but dormant (no hotspots/auto-advance; polls wake triggers instead)
        float lastEngagementTime; // last Idle frame any engagement signal was true; base of the sleep timer
        readonly HashSet<SlideHotspot> hovered = new HashSet<SlideHotspot>();
        readonly List<Vector2> hotspotLerpScratch = new List<Vector2>(); // reused UV buffer for PushHotspotLerpPoints
        readonly List<float> hotspotLerpCenterScratch = new List<float>(); // reused zone-center buffer (effective-extent centers) for PushHotspotLerpPoints
        Slide lerpOrderWarnedSlide; // one hotspot mis-order warning per slide (PushHotspotLerpPoints)
        readonly List<SlideHotspot> columnScratch = new List<SlideHotspot>(); // reused interactable-hotspot buffer for column hover

        readonly InImageHotspotSelector inImageSelector = new InImageHotspotSelector();
        IHotspotSelector activeSelector;
        HotspotSelectionMode lastHotspotMode;
        Slide selectorSlide;

        public SlideshowState State => state;
        public Slide CurrentSlide => currentSlide;
        public bool IsAsleep => asleep;

        void Start()
        {
            if (startSlidePrefab == null || style == null || slideCanvas == null || video == null)
            {
                Debug.LogError("[SlideshowController] Missing references (start slide / style / slide canvas / video).", this);
                enabled = false;
                return;
            }
            if (settings == null)
                Debug.LogWarning("[SlideshowController] No InteractionSettings asset assigned — using built-in defaults.", this);
            if (blackout != null)
                blackout.alpha = 0f;

            lastHotspotMode = hotspotMode;
            activeSelector = ResolveSelector();

            HideAllSlidesAtStartup();

            // Boot asleep when the start slide IS the screensaver — inferred rather than a separate
            // flag, so an "asleep on a content slide" contradiction is unrepresentable.
            asleep = sleepTarget != null && sleepTarget.IsValid && sleepTarget.targetSlide == startSlidePrefab;
            if (asleep && (wakeTarget == null || !wakeTarget.IsValid))
                Debug.LogError("[SlideshowController] Booting asleep but wakeTarget has no target slide — the show can never wake.", this);
            lastEngagementTime = Time.time;

            state = SlideshowState.FadingIn;
            currentSlide = ShowSlide(startSlidePrefab);
            StartCoroutine(InitialReveal());
        }

        IHotspotSelector ResolveSelector()
        {
            if (hotspotMode == HotspotSelectionMode.BottomRow)
            {
                if (hotspotRow != null)
                    return hotspotRow;
                Debug.LogWarning("[SlideshowController] hotspotMode is BottomRow but no HotspotRowView is assigned — using in-image selection.", this);
            }
            return inImageSelector;
        }

        /// <summary>(Re)point the active selector at the current slide, matching the show state.</summary>
        void ActivateSelectorForCurrentSlide()
        {
            if (activeSelector == null)
                return;
            if (currentSlide != null && state == SlideshowState.Idle && !asleep)
            {
                activeSelector.OnSlideChanged(currentSlide);
                selectorSlide = currentSlide;
                activeSelector.SetVisible(true);
            }
            else
            {
                activeSelector.SetVisible(false);
            }
        }

        IEnumerator InitialReveal()
        {
            yield return RevealRoutine(currentSlide);
            EnterIdle();
        }

        void Update()
        {
            if (hotspotMode != lastHotspotMode)
            {
                lastHotspotMode = hotspotMode;
                IHotspotSelector previous = activeSelector;
                activeSelector = ResolveSelector();
                if (previous != null && previous != activeSelector)
                    previous.SetVisible(false);
                selectorSlide = null;
                ActivateSelectorForCurrentSlide();
            }

            UpdateCursorSuppression();

            if (state != SlideshowState.Idle || currentSlide == null)
                return;

            float dt = Time.deltaTime;
            UpdateDevZone();

            // Active interaction zone: from the tracked user's depth, else the dev arrow-key
            // override. Hover highlights the aimed hotspot; only Select dwells and fires.
            UserPointerManager.PointerState activeBody = null;
            UserPointerManager pm = pointers != null ? pointers.pointerManager : null;
            if (pm != null && pm.ActiveUserId >= 0)
                pm.States.TryGetValue(pm.ActiveUserId, out activeBody);
            bool hasBody = activeBody != null && activeBody.HasBody;
            // Floor-button model: pad occupancy replaces the depth-zone hit-testing for the
            // skeleton (the mouse keeps its hover/dwell path as a dev fallback). The tracker's
            // digit-key simulation counts as a body so the model can be exercised sensor-free.
            bool floorMode = interactionModel == InteractionModel.FloorButtons && floorButtons != null
                             && (hasBody || floorButtons.HasBody);
            InteractionZone zone;
            if (floorMode)
            {
                zone = floorButtons.AnyOccupied ? InteractionZone.Select
                     : floorButtons.InApproachZone ? InteractionZone.Hover
                     : InteractionZone.None;
            }
            else if (hasBody)
            {
                float z = activeBody.BodyPosition.z; // wall at negative Z, so smaller = closer
                zone = z <= pm.maxSelectZ ? InteractionZone.Select
                     : z <= pm.maxHoverZ ? InteractionZone.Hover
                     : InteractionZone.None;
            }
            else
            {
                zone = devZone;
            }

            // Screensaver presence signals, from the model-agnostic primitives (not the on-screen
            // cursor, which the floor-button model hides). In the mouse-override modes the synthetic
            // user is pinned inside the Select zone and "pointing" whenever a mouse exists, so its
            // body/zone/pointing signals are artifacts — mouse movement is the activity signal there.
            bool mouseDriven = pm != null && pm.IsMouseDriven;
            bool mouseActive = pointers != null && pointers.MouseRecentlyActive;
            ScanBodiesForZones(pm, out bool bodyInHoverZone, out bool bodyInSelectZone);
            bool padOccupied = floorButtons != null && floorButtons.AnyOccupied;
            bool padApproach = floorButtons != null && (floorButtons.InApproachZone || floorButtons.PreviewIndex >= 0);

            if (asleep)
            {
                bool wake = mouseDriven
                    ? mouseActive || (wakeOnButtonPress && padOccupied) || (wakeOnButtonHover && padApproach)
                    : (wakeOnHoverZone && bodyInHoverZone) || (wakeOnSelectZone && bodyInSelectZone)
                      || (wakeOnButtonPress && padOccupied) || (wakeOnButtonHover && padApproach);
                if (wake)
                {
                    string bodies = "";
                    if (pm != null)
                        foreach (var kv in pm.States)
                            if (kv.Value.HasBody)
                                bodies += $" u{kv.Key}:z={kv.Value.BodyPosition.z:F2}";
                    Debug.Log($"[SlideshowController] Wake signals: mode={(pm != null ? pm.pointingMode.ToString() : "no-pm")} " +
                              $"mouseDriven={mouseDriven} mouseActive={mouseActive} hover={bodyInHoverZone} select={bodyInSelectZone} " +
                              $"padOccupied={padOccupied} padApproach={padApproach} devZone={devZone} bodies=[{bodies} ] t={Time.time:F2}");
                    Wake();
                }
                return; // dormant: no hotspot hit-test/dwell, no auto-advance, no video prep, no selector/helper tick
            }

            bool highlightEnabled = zone != InteractionZone.None;
            bool dwellEnabled = zone == InteractionZone.Select;

            // Step-off rearm (DepthZones' analog of the floor-pad arming): latched by EnterIdle,
            // held until the active user is seen back past the back-out line. No tracked body — or
            // the plain MouseOverride mode, whose synthetic body is pinned at z=0 — counts as
            // rearmed (a dev mouse can't step off; matches the floor buttons' no-body semantics).
            if (depthRearmPending && (interactionModel != InteractionModel.DepthZones
                                      || !hasBody
                                      || pm.pointingMode == PointingMode.MouseOverride
                                      || activeBody.BodyPosition.z >= pm.MaxBackoutZ))
                depthRearmPending = false;

            // Navigation guard: stop a cursor parked over the same spot from re-triggering the
            // freshly loaded slide. TimedDebounce holds dwell off for a window after the slide
            // became interactive; RequireReentry (handled per-hotspot in UpdateHover) holds dwell
            // off until the cursor has left the hotspot's zone once. In floor mode the guard also
            // gates pad settling (belt-and-braces on top of the step-off arming).
            bool requireRelease = style.navigationGuard == NavigationGuardMode.RequireReentry;
            bool debounceClosed = style.navigationGuard == NavigationGuardMode.TimedDebounce &&
                                  Time.time - idleEnteredTime < style.navigationDebounceSeconds;
            if (debounceClosed || depthRearmPending)
            {
                dwellEnabled = false;
                highlightEnabled = false; // non-interactable window: no preview highlight either
            }

            // Backup-cursor coaching, owned per-frame here (EnterIdle only seeds the value):
            //  • auto-advance slides show it once the back-out suppression window has elapsed —
            //    i.e. exactly when stepping back can actually advance the slide (gate below);
            //  • while the step-off rearm is the only gate left (debounce done), it coaches the
            //    step-back that re-arms hotspots. Its fill already tracks DepthBackoutProximity01.
            bool backoutReady = Time.time - idleEnteredTime >= style.backoutMinSeconds;
            Kondo.UI.AnimatedCursorGraphic.SetBackupMode(
                (currentSlide.AutoAdvanceTarget != null && backoutReady) ||
                (depthRearmPending && !debounceClosed));

            var screenPoints = pointers != null ? pointers.ScreenPoints : null;

            PushHotspotLerpPoints(pm);

            SlideHotspot firedHotspot = null;
            SlideHotspot prepCandidate = null;
            float bestDwell = 0f;

            // Each pointer hovers at most one hotspot. Two selection schemes:
            //  • Horizontal-only pointing: each interactable hotspot owns a horizontal extent —
            //    its equal-width column slot by default, or its authored extent when the settings'
            //    useHotspotExtents toggle honors overrides (the same zones the SpineHotspotLerp
            //    cursor glides between). The skeleton's RAW aim X (pre-remap spine u) picks the
            //    extent — never the drawn cursor, which the lerp pins onto hover points that can
            //    sit outside their own zone — while the dev mouse uses its own X. With default
            //    extents some hotspot is always hovered; authored extents may leave gaps (nothing
            //    hovered) or overlap (the already-hovered hotspot wins, else the nearest extent
            //    center). The already-hovered hotspot's extent is widened by the exit multiplier
            //    so boundary jitter doesn't flap the dwell between neighbors.
            //  • 2D pointing: the nearest zone point within radius; an already-hovered hotspot
            //    keeps its hover out to radius × the exit multiplier (hysteresis).
            hovered.Clear();
            SlideHotspot skeletonHovered = null;
            SlideHotspot mouseHovered = null;
            float skeletonHoverDist = 0f;
            bool horizontalHover = pm != null && pm.IsHorizontalPointing;
            if (horizontalHover)
            {
                // Interactable hotspots in hierarchy order — the same order PushHotspotLerpPoints
                // feeds the lerp cursor, so the hovered column is the zone the cursor glides in.
                columnScratch.Clear();
                foreach (SlideHotspot hotspot in currentSlide.Hotspots)
                    if (hotspot.IsInteractable)
                        columnScratch.Add(hotspot);
            }
            if (screenPoints != null)
            {
                for (int i = 0; i < screenPoints.Count; i++)
                {
                    // Floor mode: the skeleton drives interaction through pad occupancy, not the
                    // on-screen cursor position — skip its point; the mouse still hit-tests.
                    if (floorMode && pointers != null && i == pointers.SkeletonPointIndex)
                        continue;
                    SlideHotspot nearest = null;
                    float nearestDist = float.MaxValue;
                    if (horizontalHover)
                    {
                        int n = columnScratch.Count;
                        if (n > 0)
                        {
                            float x = screenPoints[i].x;
                            if (pointers != null && i == pointers.SkeletonPointIndex && !float.IsNaN(pointers.SkeletonAimX))
                                x = pointers.SkeletonAimX; // the aim picks the extent, never the drawn/remapped cursor
                            x = Mathf.Clamp(x, 0f, Screen.width); // edge-margin pixels behave like the old edge-column clamp
                            bool useExtents = useHotspotExtents;
                            float bestCenterDist = float.MaxValue;
                            for (int c = 0; c < n; c++)
                            {
                                columnScratch[c].GetExtent01(c, n, useExtents, out float min01, out float max01);
                                float min = min01 * Screen.width;
                                float max = max01 * Screen.width;
                                // Stickiness: the already-hovered hotspot keeps the pointer until
                                // X clears its extent widened by the exit multiplier, so boundary
                                // jitter doesn't flap the dwell between neighbors.
                                float slack = columnScratch[c].IsHovered
                                    ? (style.hotspotExitRadiusMultiplier - 1f) * (max - min) * 0.5f
                                    : 0f;
                                if (x < min - slack || x > max + slack)
                                    continue;
                                if (columnScratch[c].IsHovered)
                                {
                                    nearest = columnScratch[c];
                                    break;
                                }
                                float d = Mathf.Abs(x - (min + max) * 0.5f);
                                if (d < bestCenterDist)
                                {
                                    bestCenterDist = d;
                                    nearest = columnScratch[c];
                                }
                            }
                            // Display-only magnet distance still measures from the drawn cursor.
                            if (nearest != null)
                                nearestDist = Mathf.Abs(screenPoints[i].x - activeSelector.ZonePoint(nearest).x);
                        }
                    }
                    else
                    {
                        foreach (SlideHotspot hotspot in currentSlide.Hotspots)
                        {
                            if (!hotspot.IsInteractable)
                                continue; // blank row spacers are never hovered
                            float radius = activeSelector.ZoneRadius(hotspot)
                                         * (hotspot.IsHovered ? style.hotspotExitRadiusMultiplier : 1f);
                            float dist = Vector2.Distance(screenPoints[i], activeSelector.ZonePoint(hotspot));
                            if (dist <= radius && dist < nearestDist)
                            {
                                nearestDist = dist;
                                nearest = hotspot;
                            }
                        }
                    }
                    if (nearest != null)
                    {
                        hovered.Add(nearest);
                        if (pointers != null && i == pointers.SkeletonPointIndex)
                        {
                            skeletonHovered = nearest;
                            skeletonHoverDist = nearestDist;
                        }
                        else
                        {
                            mouseHovered = nearest;
                        }
                    }
                }
            }

            // What the active interaction is aiming at: in floor mode the occupied pad's hotspot
            // (else the preview pad's), otherwise the tracked user's aim, else the dev mouse.
            IReadOnlyList<SlideHotspot> hotspots = currentSlide.Hotspots;
            SlideHotspot pointed;
            if (floorMode)
            {
                pointed = null;
                for (int i = 0; i < hotspots.Count && i < floorButtons.Count; i++)
                {
                    if (hotspots[i].IsInteractable && floorButtons.IsOccupied(i))
                    {
                        pointed = hotspots[i];
                        break;
                    }
                }
                int preview = floorButtons.PreviewIndex;
                if (pointed == null && preview >= 0 && preview < hotspots.Count && hotspots[preview].IsInteractable)
                    pointed = hotspots[preview];
                if (pointed == null)
                    pointed = mouseHovered;
            }
            else
            {
                pointed = hasBody ? skeletonHovered : mouseHovered;
            }

            // Only pull the cursor toward a hotspot when hovering actually counts (Hover/Select).
            // Floor mode drives no cursor, so neither magnetism nor the hotspot kind apply.
            // Horizontal-only pointing modes place the cursor themselves (SpineHotspotLerp glides
            // onto the hover points), and the selector's zone point can sit far from the drawn
            // cursor — in BottomRow mode it is the bottom-row label, so any magnet pull drags the
            // cursor down-screen toward an invisible label. No magnetism in those modes.
            ApplyHotspotMagnetism(!floorMode && !horizontalHover && highlightEnabled ? skeletonHovered : null,
                                  skeletonHoverDist);
            // Tell the active cursor which look the aligned hotspot wants (drives the animated cursor).
            ApplyCursorKind(!floorMode && highlightEnabled ? pointed : null);

            for (int i = 0; i < hotspots.Count; i++)
            {
                SlideHotspot hotspot = hotspots[i];
                if (!hotspot.IsInteractable)
                    continue; // blank row spacers neither highlight nor dwell
                bool h;
                bool de;
                float settleOverride = -1f;
                float extHighlight = -1f;
                if (floorMode)
                {
                    // Pad i drives hotspot i. Occupied = hovered; occupied AND armed (the user
                    // was seen off the pad since the slide loaded / last fire) = settling toward
                    // fire, at the tracker's settle duration. The laterally nearest pad fades
                    // its highlight up with proximity, starting at the highlight radius — which
                    // can reach beyond the hover line that gates PreviewIndex, so the fade keys
                    // off NearestPadIndex; the mouse keeps its normal hover/dwell as a dev fallback.
                    bool occupiedPad = i < floorButtons.Count && floorButtons.IsOccupied(i);
                    bool previewPad = floorButtons.PreviewIndex == i;
                    bool mouseHover = hovered.Contains(hotspot); // skeleton point skipped above
                    float approach = floorButtons.NearestPadIndex == i
                        ? floorButtons.HighlightStrength01(i)
                        : 0f;
                    bool fadePad = previewPad || approach > 0f;
                    h = occupiedPad || fadePad || (highlightEnabled && mouseHover);
                    de = (occupiedPad && floorButtons.IsArmed(i) && !debounceClosed)
                         || (mouseHover && dwellEnabled);
                    if (occupiedPad)
                        settleOverride = floorButtons.config.settleSeconds;
                    extHighlight = occupiedPad ? 1f
                        : (highlightEnabled && mouseHover) ? -1f // dev mouse keeps its instant preview snap
                        : fadePad ? approach
                        : -1f;                                   // other pads: h is false, value unused
                }
                else
                {
                    h = highlightEnabled && hovered.Contains(hotspot);
                    de = dwellEnabled;
                }
                if (hotspot.UpdateHover(h, de, requireRelease, dt, settleOverride, extHighlight) && firedHotspot == null)
                    firedHotspot = hotspot;

                if (hotspot.Dwell01 > bestDwell)
                {
                    bestDwell = hotspot.Dwell01;
                    prepCandidate = hotspot;
                }
            }

            // Active user's normalized depth (hover 0 → select 1), driving the row-label background fill.
            // Floor mode: full fill while standing on a pad, else the approach depth. In the
            // dev/no-body case, approximate it from the simulated zone so it can be exercised.
            float proximity01;
            if (floorMode)
                proximity01 = floorButtons.AnyOccupied ? 1f : hasBody ? pm.DepthProximity01(activeBody) : 0f;
            else
                proximity01 = hasBody
                    ? pm.DepthProximity01(activeBody)
                    : (devZone == InteractionZone.Select ? 1f : devZone == InteractionZone.Hover ? 0.5f : 0f);
            activeSelector.Tick(currentSlide.Hotspots, proximity01, dt);
            // Hover-point icons: the hovered hotspot's icon fills/grows/opacifies with the same
            // proximity; the rest hold their base look. Unticked icons (toggle off, or any
            // non-Idle state) fade themselves out.
            if (style.hotspotIconsEnabled)
                for (int i = 0; i < hotspots.Count; i++)
                    hotspots[i].TickIcon(proximity01);
            UpdateHelperText(zone, pointed);

            bool autoFired = currentSlide.TickAutoAdvance(dt);
            // Auto-advance slides mirror the overlay hold: they advance either when the countdown
            // expires (above) or when the engaged user steps back past the back-out line, so the
            // next visitor isn't stuck waiting out the full delay. The back-out is suppressed for the
            // first backoutMinSeconds; AutoAdvanceBackedOut still runs each frame to keep its
            // engagement latch current during that window.
            if (!autoFired && currentSlide.AutoAdvanceTarget != null)
            {
                bool backedOut = AutoAdvanceBackedOut();
                if (backedOut && Time.time - idleEnteredTime >= style.backoutMinSeconds)
                    autoFired = true;
            }

            // Pre-open the most likely transition video so its first frame sits ready
            // under the slide before the reveal. A dwelling hotspot wins; otherwise a
            // hover-zone aim warms its clip up before the visitor steps forward; otherwise
            // the auto countdown — or an engaged user on an auto-advance slide, whose
            // back-out could fire the advance well before the countdown window.
            SlideTransitionTarget prepTarget = null;
            if (prepCandidate != null)
                prepTarget = prepCandidate.action == HotspotAction.Transition ? prepCandidate.Target : null;
            else if (pointed != null)
                prepTarget = pointed.action == HotspotAction.Transition ? pointed.Target : null;
            else if (autoBackoutEngaged || currentSlide.AutoAdvanceTimeRemaining <= style.autoIndicatorWindowSeconds + 1f)
                prepTarget = currentSlide.AutoAdvanceTarget;
            if (prepTarget != null && prepTarget.kind == TransitionKind.Video &&
                !string.IsNullOrEmpty(prepTarget.transitionVideoPath))
                video.Prepare(prepTarget.transitionVideoPath);

            if (firedHotspot != null)
            {
                if (firedHotspot.action == HotspotAction.ShowOverlay)
                    StartCoroutine(OverlayRoutine(firedHotspot));
                else
                    BeginTransition(firedHotspot.Target, firedHotspot);
            }
            else if (autoFired)
            {
                BeginTransition(currentSlide.AutoAdvanceTarget);
            }
            else
            {
                // Sleep timer. Engagement is a strict superset of the wake signals, so a frame with
                // any wake signal refreshes the timer instead of testing it — sleeping straight into
                // an instant re-wake is unrepresentable. Mouse-driven modes ignore the synthetic
                // user's always-on body/zone/pointing artifacts (the show could never sleep);
                // mouse movement is the signal there instead.
                bool engaged = mouseDriven
                    ? mouseActive || padOccupied || padApproach // pads incl. digit-key sim
                    : bodyInHoverZone || bodyInSelectZone || padOccupied || padApproach
                      || zone != InteractionZone.None // incl. the arrow-key devZone
                      || hovered.Count > 0
                      || (hasBody && activeBody.Sample.IsPointing)
                      || mouseActive;
                if (engaged)
                    lastEngagementTime = Time.time;
                else if (sleepTarget != null && sleepTarget.IsValid && style.sleepTimeoutSeconds > 0f
                         && Time.time - lastEngagementTime >= style.sleepTimeoutSeconds)
                    Sleep();
            }
        }

        /// <summary>
        /// Hide the pointer cursor(s) while they can't do anything, so they only fade in once the
        /// freshly-loaded slide is actually interactable: (1) all through a slide-to-slide transition
        /// (the cursor mustn't linger over the transition video / blackout), (2) through the new
        /// slide's interaction-gating window after it reaches Idle — the navigation debounce for a
        /// hotspot slide, the back-out minimum for an auto-advance slide — and (3) through an
        /// overlay's back-out minimum, after which the (flipped) Backup cursor fades in exactly
        /// when the visitor's step-back can close the overlay.
        /// </summary>
        void UpdateCursorSuppression()
        {
            UserPointerManager pm = pointers != null ? pointers.pointerManager : null;
            if (pm != null)
                pm.SuppressCursors =
                    // Floor buttons: the row labels + hotspot graphics are the feedback; the
                    // skeleton cursor stays hidden (the synthetic mouse-override cursor is the
                    // pointer in the mouse dev modes, so it stays).
                    (interactionModel == InteractionModel.FloorButtons && !pm.IsMouseDriven)
                    || ShouldSuppressCursor();
        }

        bool ShouldSuppressCursor()
        {
            if (asleep)
                return true; // no cursor over the screensaver
            if (state == SlideshowState.OverlayShowing)
                // Nothing is actionable during the overlay's back-out suppression window
                // (hotspots are faded out, stepping back is ignored), so hide the cursor
                // until the Backup cursor can actually do something.
                return Time.time - overlayOpenTime < (style != null ? style.backoutMinSeconds : 0f);
            if (state != SlideshowState.Idle)
                return true; // mid slide-to-slide transition
            // Freshly loaded slide: stay hidden until its interaction gate opens, then fade in.
            return Time.time - idleEnteredTime < CursorInteractableDelaySeconds();
        }

        /// <summary>
        /// Seconds after a slide becomes Idle before its cursor can act (and so is shown): the earliest
        /// of the guard timers gating this slide — the auto-advance back-out minimum, and, for a hotspot
        /// slide under the timed-debounce guard, the navigation debounce. The cursor fades in as soon as
        /// it can do *something* (dwell a hotspot or back out), so a slide gated by both appears at the
        /// earlier mark. Both windows are measured from <see cref="idleEnteredTime"/>, matching the
        /// dwell/back-out gates in Update. Zero when nothing time-gates the slide.
        /// </summary>
        float CursorInteractableDelaySeconds()
        {
            if (currentSlide == null || style == null)
                return 0f;
            float delay = float.PositiveInfinity;
            if (currentSlide.AutoAdvanceTarget != null)
                delay = Mathf.Min(delay, style.backoutMinSeconds);
            if (style.navigationGuard == NavigationGuardMode.TimedDebounce &&
                currentSlide.Hotspots != null && currentSlide.Hotspots.Count > 0)
                delay = Mathf.Min(delay, style.navigationDebounceSeconds);
            return float.IsPositiveInfinity(delay) ? 0f : delay;
        }

        /// <summary>Dev fallback: arrow keys cycle the simulated zone None→Hover→Select (used only when no body supplies depth).</summary>
        void UpdateDevZone()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null)
                return;
            if (kb.upArrowKey.wasPressedThisFrame)
                devZone = (InteractionZone)Mathf.Min((int)devZone + 1, (int)InteractionZone.Select);
            else if (kb.downArrowKey.wasPressedThisFrame)
                devZone = (InteractionZone)Mathf.Max((int)devZone - 1, (int)InteractionZone.None);
        }

        /// <summary>
        /// Coach the visitor: not aiming at a hotspot (or too far) → stand in front; aiming from
        /// the Hover zone → step forward to proceed; aiming from the Select zone → proceeding.
        /// </summary>
        void UpdateHelperText(InteractionZone zone, SlideHotspot pointed)
        {
            if (helperText == null)
                return;
            string msg;
            if (pointed == null || zone == InteractionZone.None)
                msg = style.helperIdleText;
            else if (zone == InteractionZone.Select)
                msg = string.Format(style.helperSelectFormat, pointed.ProceedLabel);
            else
                msg = string.Format(style.helperHoverFormat, pointed.ProceedLabel);
            helperText.SetMessage(msg);
        }

        /// <summary>
        /// Display-only cursor pull toward the hovered hotspot's center for the active
        /// skeleton user. Hit-testing never sees this (stickiness is hysteresis's job);
        /// the pull just makes the cursor visibly settle onto the target. The weight
        /// expires in UserPointerManager if we stop refreshing it (e.g. on transition).
        /// </summary>
        void ApplyHotspotMagnetism(SlideHotspot hotspot, float distToCenter)
        {
            if (hotspot == null || style.hotspotMagnetStrength <= 0f ||
                pointers == null || pointers.pointerManager == null)
                return;
            if (!pointers.pointerManager.States.TryGetValue(pointers.pointerManager.ActiveUserId, out var st))
                return;

            // Proximity fades the pull in toward the center and to zero at the enter
            // radius, so there is no tug at the hysteresis annulus.
            float proximity = 1f - Mathf.Clamp01(distToCenter / Mathf.Max(activeSelector.ZoneRadius(hotspot), 1e-3f));
            Vector2 centerPx = activeSelector.ZonePoint(hotspot);
            st.MagnetUv = new Vector2(centerPx.x / Screen.width, centerPx.y / Screen.height);
            st.MagnetWeight = style.hotspotMagnetStrength * proximity;
            st.MagnetSetTime = Time.time;
        }

        /// <summary>
        /// Feed the SpineHotspotLerp pointing mode: push the current slide's interactable
        /// hotspots' authored hover points (screen UV) to the pointer manager. Refreshed every
        /// Idle frame like the magnetism write-back; the manager expires them when we stop
        /// (transitions, overlays, sleep), which drops the mode back to plain spine pointing.
        /// </summary>
        void PushHotspotLerpPoints(UserPointerManager pm)
        {
            if (pm == null || pm.pointingMode != PointingMode.SpineHotspotLerp)
                return;
            hotspotLerpScratch.Clear();
            columnScratch.Clear();
            foreach (SlideHotspot hotspot in currentSlide.Hotspots)
            {
                if (!hotspot.IsInteractable)
                    continue; // blank row spacers never get a zone
                Vector2 px = hotspot.ScreenPoint;
                hotspotLerpScratch.Add(new Vector2(px.x / Screen.width, px.y / Screen.height));
                columnScratch.Add(hotspot);
            }
            // Zone centers the glide lerps between: the effective-extent centers, so the cursor's
            // zones always match the hit-test's (equal-column centers (i+0.5)/n unless extents
            // are authored AND the settings toggle honors them).
            hotspotLerpCenterScratch.Clear();
            bool useExtents = useHotspotExtents;
            for (int i = 0; i < columnScratch.Count; i++)
            {
                columnScratch[i].GetExtent01(i, columnScratch.Count, useExtents, out float min01, out float max01);
                hotspotLerpCenterScratch.Add((min01 + max01) * 0.5f);
            }
            // The glide lerps hierarchy-adjacent points and the hit-test gives zone k to the
            // k-th interactable hotspot, so both assume the children are authored left-to-right.
            // Equal X values are fine (hotspots sharing one hover point own adjacent zones).
            if (currentSlide != lerpOrderWarnedSlide)
            {
                lerpOrderWarnedSlide = currentSlide;
                for (int i = 1; i < hotspotLerpScratch.Count; i++)
                {
                    if (hotspotLerpScratch[i].x < hotspotLerpScratch[i - 1].x)
                    {
                        Debug.LogWarning($"[SlideshowController] Slide '{currentSlide.name}': interactable hotspot " +
                            $"hover points are not left-to-right in hierarchy order (index {i}) — the cursor will " +
                            "jump sideways between zones and columns won't match the glide. Reorder the hotspot " +
                            "children.", currentSlide);
                        break;
                    }
                }
                for (int i = 1; i < hotspotLerpCenterScratch.Count; i++)
                {
                    if (hotspotLerpCenterScratch[i] < hotspotLerpCenterScratch[i - 1])
                    {
                        Debug.LogWarning($"[SlideshowController] Slide '{currentSlide.name}': authored hotspot " +
                            $"extents are not left-to-right in hierarchy order (index {i}) — the SpineHotspotLerp " +
                            "cursor will glide sideways between zones. Reorder the hotspot children or fix the " +
                            "extents.", currentSlide);
                        break;
                    }
                }
            }
            pm.SetHotspotLerpPoints(hotspotLerpScratch, hotspotLerpCenterScratch);
        }

        /// <summary>
        /// Report the aligned hotspot's <see cref="CursorKind"/> to the active user's cursor
        /// (BeckonForward when nothing is aligned). This is the only place the slideshow's
        /// per-hotspot tag reaches the pointing side; the manager expires it if we stop
        /// refreshing it (e.g. during a transition), mirroring the magnetism channel.
        /// </summary>
        void ApplyCursorKind(SlideHotspot hotspot)
        {
            if (pointers == null || pointers.pointerManager == null)
                return;
            if (!pointers.pointerManager.States.TryGetValue(pointers.pointerManager.ActiveUserId, out var st))
                return;
            st.HoveredCursorKind = hotspot == null ? CursorKind.BeckonForward : hotspot.cursorKind;
            st.HotspotKindSetTime = Time.time;
        }

        /// <summary>
        /// In-slide overlay: hotspots fade away, the slide content zooms toward the
        /// hotspot's hover point while its mask/text fade on, hold, then everything reverses.
        /// </summary>
        IEnumerator OverlayRoutine(SlideHotspot hotspot)
        {
            Debug.Log($"[SlideshowController] Overlay fired: '{hotspot.name}' on '{currentSlide.name}' t={Time.time:F2}");
            overlayOpenTime = Time.time; // back-out is suppressed until backoutMinSeconds after this (assigned before the state flip below — ShouldSuppressCursor reads it only in OverlayShowing)
            // FloorButtons back-out is measured from the pad that fired this overlay (hotspot
            // index = pad index): stepping outside its radius in any direction ends the hold.
            int padIndex = -1;
            for (int i = 0; i < currentSlide.Hotspots.Count; i++)
                if (currentSlide.Hotspots[i] == hotspot)
                {
                    padIndex = i;
                    break;
                }
            state = SlideshowState.OverlayShowing;
            // Flag the Backup cursor (step back to exit) up front, but the cursor stays
            // alpha-hidden (ShouldSuppressCursor) until backoutMinSeconds has elapsed — it fades
            // in already in Backup form exactly when stepping back can end the hold.
            Kondo.UI.AnimatedCursorGraphic.SetBackupMode(true);
            activeSelector?.SetVisible(false);
            helperText?.SetVisible(false);
            minimap?.SetVisible(false); // restored by EnterIdle when the overlay ends
            Slide slide = currentSlide;
            slide.CancelAutoAdvance();

            // Zoom toward the hotspot's Hover Point (its `point`), not the bottom-row label.
            // Captured before anything scales.
            Vector3 zoomPointWorld = hotspot.PointWorld;
            foreach (SlideHotspot h in slide.Hotspots)
            {
                h.ResetDwell(snapAlpha: false);
                Fading.Fade(this, h.group, 0f, style.overlayHotspotsFadeSeconds);
            }
            slide.ZoomTowardWorldPoint(zoomPointWorld, hotspot.OverlayZoomScale, style.overlayZoomSeconds);
            yield return new WaitForSeconds(style.overlayHotspotsFadeSeconds);

            float slowestIn = 0f;
            foreach (SlideFadeInElement element in hotspot.overlayElements)
            {
                if (element == null)
                    continue;
                element.Play(this);
                slowestIn = Mathf.Max(slowestIn, element.Delay + element.Duration);
            }

            // Let the zoom-in and element fade-ins fully settle before the hold becomes
            // interruptible. Breaking out mid-fade-in would leave each element's still-pending
            // Play() fade coroutine (possibly still in its Delay) running after PlayOut() below,
            // stranding the element at full alpha — and the zoom-in is finished by now too, so
            // an early ZoomTo(1f) reverses cleanly from a settled scale.
            if (slowestIn > 0f)
                yield return new WaitForSeconds(slowestIn);

            // Hold the overlay open, but end early if the visitor backs out — FloorButtons: steps
            // outside the firing pad's back-out radius in any direction; DepthZones: steps back
            // past the back-out line — so the next person isn't stuck waiting out the full
            // duration. The early exit is suppressed for the first backoutMinSeconds so a brief
            // wobble right after opening can't immediately cancel it. The reverse below still
            // plays in full.
            for (float held = 0f; held < hotspot.OverlayDuration; held += Time.deltaTime)
            {
                if (Time.time - overlayOpenTime >= style.backoutMinSeconds && !ActiveUserWithinBackoutZone(padIndex))
                {
                    Debug.Log($"[SlideshowController] Overlay '{hotspot.name}' ended early: active user backed out t={Time.time:F2}");
                    break;
                }
                yield return null;
            }

            float slowestOut = 0f;
            foreach (SlideFadeInElement element in hotspot.overlayElements)
            {
                if (element == null)
                    continue;
                element.PlayOut(this);
                slowestOut = Mathf.Max(slowestOut, element.Duration);
            }
            slide.ZoomTo(1f, style.overlayZoomSeconds);
            yield return new WaitForSeconds(Mathf.Max(slowestOut, style.overlayZoomSeconds));

            foreach (SlideHotspot h in slide.Hotspots)
                Fading.Fade(this, h.group, h.IdleAlpha, style.overlayHotspotsFadeSeconds);
            yield return new WaitForSeconds(style.overlayHotspotsFadeSeconds);

            EnterIdle();
        }

        /// <summary>
        /// True while the active user still counts as engaged for back-out purposes. FloorButtons
        /// model: within the back-out radius of pad <paramref name="padIndex"/> (any pad when -1) —
        /// stepping outside it in ANY direction backs out. DepthZones model (or no position signal):
        /// at or within the back-out depth line. Returns true when there is no tracked body driving
        /// the interaction (dev mouse / no sensor), since a mouse can't "step off" and overlays
        /// shouldn't self-cancel without a position source. (Wall at negative Z, so a smaller z is
        /// closer than MaxBackoutZ.)
        /// </summary>
        bool ActiveUserWithinBackoutZone(int padIndex = -1)
        {
            if (interactionModel == InteractionModel.FloorButtons && floorButtons != null)
            {
                bool? within = floorButtons.WithinBackoutRadius(padIndex);
                if (within.HasValue)
                    return within.Value;
                // No position signal (mouse-only) — fall through to the depth-line rule, which
                // treats a missing body as engaged.
            }
            UserPointerManager pm = pointers != null ? pointers.pointerManager : null;
            if (pm == null || pm.ActiveUserId < 0)
                return true;
            if (!pm.States.TryGetValue(pm.ActiveUserId, out var st) || !st.HasBody)
                return true;
            return st.BodyPosition.z <= pm.MaxBackoutZ;
        }

        /// <summary>
        /// True on the frame the active user steps back out of an auto-advancing slide. Only a genuine
        /// step-back counts: the user must have first been seen within the back-out line during this
        /// idle period (latched in <see cref="autoBackoutEngaged"/>), so a visitor merely standing far
        /// away — or no tracked body at all — never fast-forwards the slide. Mirrors the overlay's
        /// back-out (which is always a genuine step-back, since overlays only open from the Select zone).
        /// </summary>
        bool AutoAdvanceBackedOut()
        {
            bool within;
            if (interactionModel == InteractionModel.FloorButtons && floorButtons != null &&
                floorButtons.WithinBackoutRadius(-1) is bool radial)
            {
                within = radial; // near any pad = engaged; leaving all radii (any direction) = back out
            }
            else
            {
                UserPointerManager pm = pointers != null ? pointers.pointerManager : null;
                if (pm == null || pm.ActiveUserId < 0)
                    return false;
                if (!pm.States.TryGetValue(pm.ActiveUserId, out var st) || !st.HasBody)
                    return false;
                within = st.BodyPosition.z <= pm.MaxBackoutZ;
            }
            if (within)
            {
                autoBackoutEngaged = true; // the user has come within the back-out zone
                return false;
            }
            return autoBackoutEngaged; // outside it, and they were engaged: back out
        }

        /// <summary>
        /// Screensaver presence: any tracked body within the Hover / Select depth zones. Unlike the
        /// interaction path this must NOT go through ActiveUserId — under the pointing selectors a
        /// non-pointing visitor never becomes active, but their body should still wake the show.
        /// Falls back to the dev arrow-key zone when nothing supplies a body, mirroring the zone
        /// computation in Update.
        /// </summary>
        void ScanBodiesForZones(UserPointerManager pm, out bool inHover, out bool inSelect)
        {
            inHover = false;
            inSelect = false;
            bool anyBody = false;
            if (pm != null)
            {
                foreach (var st in pm.States.Values)
                {
                    if (!st.HasBody)
                        continue;
                    anyBody = true;
                    if (st.BodyPosition.z <= pm.maxHoverZ)
                        inHover = true;
                    if (st.BodyPosition.z <= pm.maxSelectZ)
                        inSelect = true;
                }
            }
            if (!anyBody)
            {
                inHover = devZone != InteractionZone.None;
                inSelect = devZone == InteractionZone.Select;
            }
        }

        void Wake()
        {
            Debug.Log($"[SlideshowController] Wake: '{currentSlide.name}' → '{wakeTarget?.targetSlide?.name}' t={Time.time:F2}");
            asleep = false;
            if (wakeTarget == null || !wakeTarget.IsValid || wakeTarget.targetSlide == currentSlide)
            {
                EnterIdle(); // misconfigured wake target: at least revive the current slide's interactions
                return;
            }
            BeginTransition(wakeTarget);
        }

        void Sleep()
        {
            Debug.Log($"[SlideshowController] Sleep: '{currentSlide.name}' → '{sleepTarget.targetSlide.name}' after {style.sleepTimeoutSeconds:F0}s idle t={Time.time:F2}");
            asleep = true;
            if (sleepTarget.targetSlide == currentSlide)
            {
                EnterIdle(); // already on the screensaver: just go dormant
                return;
            }
            BeginTransition(sleepTarget);
        }

        void BeginTransition(SlideTransitionTarget target, SlideHotspot from = null)
        {
            if (target == null || target.targetSlide == null)
            {
                Debug.LogError($"[SlideshowController] Transition fired on '{currentSlide.name}' with no target slide — ignoring.", this);
                return;
            }

            Debug.Log($"[SlideshowController] {target.kind} transition: '{currentSlide.name}' → '{target.targetSlide.name}' t={Time.time:F2}");
            pendingTarget = target;
            pendingFromHotspot = from;
            activeSelector?.SetVisible(false);
            helperText?.SetVisible(false);
            minimap?.SetVisible(false); // restored by EnterIdle when the transition lands
            currentSlide.CancelAutoAdvance();

            if (target.kind == TransitionKind.Video)
                StartCoroutine(VideoTransition());
            else if (target.kind == TransitionKind.Crossfade)
                StartCoroutine(CrossfadeTransition(target.CrossfadeSeconds(style)));
            else
                StartCoroutine(BlackTransition(target.FadeThroughBlackSeconds(style)));
        }

        IEnumerator VideoTransition()
        {
            state = SlideshowState.AwaitingVideo;
            video.Prepare(pendingTarget.transitionVideoPath);

            float deadline = Time.time + style.videoPrepTimeoutSeconds;
            while (!video.IsFirstFrameReady && !video.HasError && Time.time < deadline)
                yield return null;

            if (!video.IsFirstFrameReady)
            {
                Debug.LogWarning($"[SlideshowController] Transition video '{pendingTarget.transitionVideoPath}' not ready " +
                                 $"(error={video.HasError}) — falling back to fade-through-black.", this);
                video.Close();
                yield return BlackTransitionRoutine(style.fadeThroughBlackSeconds);
                yield break;
            }

            state = SlideshowState.FadingOut;
            yield return FadeAndWait(currentSlide.Group, 0f, style.slideFadeOutSeconds);

            currentSlide.OnHidden();
            currentSlide.gameObject.SetActive(false);
            currentSlide = null;

            state = SlideshowState.PlayingVideo;
            bool videoDone = false;
            video.Play(() => videoDone = true);

            // Show the next slide now, invisible above the playing video, so its own
            // background video (if any) has the whole transition to open and prep.
            Slide incoming = ShowSlide(pendingTarget.targetSlide);

            while (!videoDone)
                yield return null;

            state = SlideshowState.FadingIn;
            currentSlide = incoming;
            yield return RevealRoutine(incoming);
            video.Close();
            EnterIdle();
        }

        /// <summary>
        /// Departing-slide zoom for the fade transitions (crossfade / fade-through-black): when a
        /// hotspot fired the pending transition, the outgoing slide zooms toward that hotspot's
        /// hover point exactly like a ShowOverlay — same per-hotspot scale, same style timing.
        /// Non-hotspot triggers (auto-advance, sleep/wake) have no hover point and fade flat.
        /// Video transitions never reach this (the clip carries the motion), except via their
        /// fade-through-black fallback, which is the same fade path and zooms with it. The zoom
        /// coroutine dies when the outgoing slide is parked; ResetForEntry restores its zoom root.
        /// </summary>
        void BeginDepartureZoom()
        {
            if (pendingFromHotspot == null || currentSlide == null)
                return;
            currentSlide.ZoomTowardWorldPoint(pendingFromHotspot.PointWorld,
                pendingFromHotspot.OverlayZoomScale, style.overlayZoomSeconds);
        }

        /// <summary>
        /// Crossfade (cross-dissolve): the incoming slide fades in on top of the outgoing one,
        /// which stays fully opaque underneath (zooming toward the firing hotspot's hover point,
        /// mirroring ShowOverlay) so the midpoint never shows through to the black canvas below.
        /// No blackout. The outgoing slide is parked once the incoming is fully opaque; enter
        /// fades then play, matching the other transitions.
        /// </summary>
        IEnumerator CrossfadeTransition(float duration)
        {
            state = SlideshowState.Crossfading;
            Slide outgoing = currentSlide;
            BeginDepartureZoom();

            // Bring the incoming slide up invisible, guaranteed above the outgoing one (both are
            // active children of slideCanvas during the dissolve, so sibling order decides depth),
            // and let its background video reach its first frame before the fade starts.
            Slide incoming = ShowSlide(pendingTarget.targetSlide);
            incoming.transform.SetAsLastSibling();
            yield return WaitForSlideReady(incoming);
            incoming.OnShown(); // background video runs as the slide dissolves in

            yield return FadeAndWait(incoming.Group, 1f, duration);

            if (outgoing != null)
            {
                outgoing.OnHidden();
                outgoing.gameObject.SetActive(false);
            }

            currentSlide = incoming;
            incoming.PlayEnterFades();
            EnterIdle();
        }

        IEnumerator BlackTransition(float duration)
        {
            yield return BlackTransitionRoutine(duration);
        }

        IEnumerator BlackTransitionRoutine(float duration)
        {
            state = SlideshowState.BlackingOut;
            BeginDepartureZoom();
            yield return FadeAndWait(blackout, 1f, duration * 0.5f);

            if (currentSlide != null)
            {
                currentSlide.OnHidden();
                currentSlide.gameObject.SetActive(false);
                currentSlide = null;
            }

            Slide incoming = ShowSlide(pendingTarget.targetSlide);
            incoming.Group.alpha = 1f; // hidden under black; enter elements stay hidden

            state = SlideshowState.BlackHold;
            yield return WaitForSlideReady(incoming);

            state = SlideshowState.BlackingIn;
            incoming.OnShown(); // background video runs as the black lifts
            yield return FadeAndWait(blackout, 0f, duration * 0.5f);

            currentSlide = incoming;
            incoming.PlayEnterFades();
            EnterIdle();
        }

        /// <summary>Wait for bg-video readiness, fade the slide in, then start its video and enter fades.</summary>
        IEnumerator RevealRoutine(Slide slide)
        {
            yield return WaitForSlideReady(slide);
            yield return FadeAndWait(slide.Group, 1f, style.slideFadeInSeconds);
            slide.OnShown();
            slide.PlayEnterFades();
        }

        IEnumerator WaitForSlideReady(Slide slide)
        {
            float deadline = Time.time + style.videoPrepTimeoutSeconds;
            while (!slide.IsReadyToShow && Time.time < deadline)
                yield return null;
            if (!slide.IsReadyToShow)
                Debug.LogWarning($"[SlideshowController] Slide '{slide.name}' background not ready in time — revealing anyway.", this);
        }

        IEnumerator FadeAndWait(CanvasGroup group, float to, float duration)
        {
            if (group == null)
                yield break;
            bool done = false;
            Fading.Fade(this, group, to, duration, 0f, () => done = true);
            while (!done)
                yield return null;
        }

        /// <summary>
        /// Show an in-scene Slide instance. Slides are NOT instantiated — the show drives the
        /// actual scene objects (their hotspot targets are in-scene references that would dangle
        /// on a clone). Reparents under <see cref="slideCanvas"/> so the slide's own non-overriding
        /// canvas inherits the −10 sorting (below the blackout), activates it, and resets its state.
        /// The reparent guard makes this idempotent (a no-op once startup has parked every slide).
        /// </summary>
        Slide ShowSlide(Slide slide)
        {
            var rect = (RectTransform)slide.transform;
            if (rect.parent != slideCanvas)
                rect.SetParent(slideCanvas, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            slide.gameObject.SetActive(true);
            slide.ResetForEntry(); // sets alpha to 0, so the slide reactivates invisibly
            return slide;
        }

        /// <summary>
        /// Park every Slide instance in the scene (including unreachable or pre-disabled ones)
        /// under <see cref="slideCanvas"/> and deactivate it, so only the start slide shows once
        /// <see cref="Start"/> reactivates it. Find-based so new slides need no wiring.
        /// </summary>
        void HideAllSlidesAtStartup()
        {
            foreach (Slide slide in FindObjectsByType<Slide>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var rect = (RectTransform)slide.transform;
                if (rect.parent != slideCanvas)
                    rect.SetParent(slideCanvas, false);
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                slide.gameObject.SetActive(false);
            }
        }

        void EnterIdle()
        {
            pendingTarget = null;
            pendingFromHotspot = null;
            state = SlideshowState.Idle;
            lastEngagementTime = Time.time; // any transition/overlay counts as engagement: full sleep window from here
            if (interactionModel == InteractionModel.FloorButtons && floorButtons != null)
            {
                // A pad only fires again after the user has been seen OFF it: whoever is still
                // standing on the pad that fired must step off before anything re-triggers.
                floorButtons.RearmAll();
                int hotspotCount = currentSlide.Hotspots != null ? currentSlide.Hotspots.Count : 0;
                if (hotspotCount > 0 && hotspotCount != floorButtons.Count)
                    Debug.LogWarning($"[SlideshowController] Slide '{currentSlide.name}' has {hotspotCount} hotspots " +
                                     $"but there are {floorButtons.Count} floor buttons — extra buttons/hotspots are inert.", currentSlide);
            }
            // DepthZones counterpart of RearmAll: whoever is still standing inside the back-out
            // line when this slide loads must be seen back past it before hotspots re-arm.
            // Self-clears on the first Idle frame when nobody is close (or nothing tracks a body).
            depthRearmPending = interactionModel == InteractionModel.DepthZones;
            // Auto-advance slides are functional overlays (timed hold + step-back back-out), so they
            // show the Backup cursor just like ShowOverlay — but only once backoutMinSeconds has
            // elapsed (Update re-evaluates each idle frame); this just seeds the elapsed==0 value.
            Kondo.UI.AnimatedCursorGraphic.SetBackupMode(
                currentSlide.AutoAdvanceTarget != null && style.backoutMinSeconds <= 0f);
            idleEnteredTime = Time.time; // start the TimedDebounce window for the new slide
            autoBackoutEngaged = false;  // re-arm the auto-advance back-out latch for the new slide
            if (!asleep)
                currentSlide.BeginAutoAdvance(); // the screensaver never advances on its own

            if (activeSelector != null)
            {
                if (asleep)
                {
                    activeSelector.SetVisible(false); // no selector row over the screensaver
                }
                else
                {
                    if (currentSlide != selectorSlide)
                    {
                        activeSelector.OnSlideChanged(currentSlide);
                        selectorSlide = currentSlide;
                    }
                    activeSelector.SetVisible(true);
                }
            }

            // Only coach when there's something to choose.
            helperText?.SetVisible(!asleep && currentSlide.Hotspots != null && currentSlide.Hotspots.Count > 0);

            // BeginTransition hid the whole minimap; fade it back in on the landing slide's
            // room. Fills keep their last state while hidden, so it reappears already correct.
            if (minimap != null)
            {
                minimap.ShowRoom(asleep ? SlideRoom.None : currentSlide.room);
                minimap.SetVisible(!asleep && currentSlide.room != SlideRoom.None);
            }
        }
    }
}
