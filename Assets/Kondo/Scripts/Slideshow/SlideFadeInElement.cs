using System.Collections;
using UnityEngine;

namespace Kondo.Slideshow
{
    /// <summary>
    /// An element (text block, focus mask, ...) that fades in after its slide has
    /// finished fading in, with timing from the shared style or a local override.
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public class SlideFadeInElement : MonoBehaviour
    {
        public SlideshowStyle style;
        public CanvasGroup group;

        [Header("Timing Override")]
        public bool overrideTiming;
        [Min(0f)] public float delaySeconds = 0.4f;
        [Min(0.01f)] public float fadeSeconds = 0.6f;

        [Header("Auto Fade-Out")]
        [Tooltip("Fade back out automatically after staying fully visible for Auto Fade Out Seconds, " +
            "independent of the overlay hold. The overlay's own PlayOut afterwards is a harmless no-op.")]
        public bool autoFadeOut;
        [Min(0f)] public float autoFadeOutSeconds = 10f;

        Coroutine autoFadeOutRoutine;

        public float Delay => overrideTiming || style == null ? delaySeconds : style.elementDefaultDelay;
        public float Duration => overrideTiming || style == null ? fadeSeconds : style.elementDefaultFadeSeconds;

        public virtual void SetHidden()
        {
            CancelAutoFadeOut();
            if (group != null)
                group.alpha = 0f;
        }

        public virtual void Play(MonoBehaviour host)
        {
            if (group != null)
                Fading.Fade(host, group, 1f, Duration, Delay);
            if (autoFadeOut && isActiveAndEnabled)
            {
                // Hosted on this element (not the controller) so the timer survives the
                // host's other coroutines — the SlidePopupVideoElement.CloseAfter pattern.
                CancelAutoFadeOut();
                autoFadeOutRoutine = StartCoroutine(AutoFadeOutAfter(Delay + Duration + autoFadeOutSeconds));
            }
        }

        public virtual void PlayOut(MonoBehaviour host)
        {
            CancelAutoFadeOut();
            if (group != null)
                Fading.Fade(host, group, 0f, Duration);
        }

        IEnumerator AutoFadeOutAfter(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            autoFadeOutRoutine = null;
            PlayOut(this);
        }

        void CancelAutoFadeOut()
        {
            if (autoFadeOutRoutine == null)
                return;
            StopCoroutine(autoFadeOutRoutine);
            autoFadeOutRoutine = null;
        }

#if UNITY_EDITOR
        protected virtual void OnValidate()
        {
            if (group == null)
                group = GetComponent<CanvasGroup>();
            else if (group.gameObject != gameObject)
                Debug.LogWarning($"[SlideFadeInElement] {name}: 'group' points to a CanvasGroup on a different " +
                    "object — its fade won't show. Assign this object's own CanvasGroup.", this);
        }
#endif
    }
}
