using System.Text;
using Kondo.Pointing;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kondo.Slideshow
{
    /// <summary>
    /// Diagnostic overlay that works in builds (toggle with F1): controller state,
    /// pointer positions, and per-hotspot point/radius/distance/dwell so hover
    /// problems are visible without the editor.
    /// </summary>
    public class SlideshowDebugHud : MonoBehaviour
    {
        public SlideshowController controller;
        public SlideshowPointerProvider pointers;
        public bool visible;

        readonly StringBuilder text = new StringBuilder(512);

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame)
                visible = !visible;
        }

        void OnGUI()
        {
            if (!visible || controller == null)
                return;

            text.Length = 0;
            text.AppendLine($"state: {controller.State}");

            UserPointerManager pm = pointers != null ? pointers.pointerManager : null;
            if (pm != null)
            {
                UserPointerManager.PointerState active = null;
                if (pm.ActiveUserId >= 0)
                    pm.States.TryGetValue(pm.ActiveUserId, out active);
                if (active != null && active.HasBody)
                {
                    float z = active.BodyPosition.z; // wall at negative Z, so smaller = closer
                    string zone = z <= pm.maxSelectZ ? "Select" : z <= pm.maxHoverZ ? "Hover" : "None";
                    text.AppendLine($"activeUser: {pm.ActiveUserId}  z={z:F2}m  zone={zone} (hover≤{pm.maxHoverZ:F2} select≤{pm.maxSelectZ:F2} backout>{pm.MaxBackoutZ:F2})");
                }
                else
                {
                    text.AppendLine($"activeUser: {(pm.ActiveUserId >= 0 ? pm.ActiveUserId.ToString() : "none")}  z=-  zone=None");
                }

                if (active != null && active.HasBody)
                    text.AppendLine($"body: x={active.BodyPosition.x:F2}m z={active.BodyPosition.z:F2}m");
            }

            FloorButtonTracker fb = controller.floorButtons;
            if (controller.interactionModel == InteractionModel.FloorButtons && fb != null)
            {
                Slide fbSlide = controller.CurrentSlide;
                text.AppendLine($"floorButtons: lineZ={fb.LineZ:F2}m preview={fb.PreviewIndex} hasBody={fb.HasBody}");
                for (int i = 0; i < fb.Count; i++)
                {
                    string target = fbSlide != null && fbSlide.Hotspots != null && i < fbSlide.Hotspots.Count
                        ? (fbSlide.Hotspots[i].IsInteractable ? fbSlide.Hotspots[i].name : "(placeholder)")
                        : "-";
                    float dwell = fbSlide != null && fbSlide.Hotspots != null && i < fbSlide.Hotspots.Count
                        ? fbSlide.Hotspots[i].Dwell01 : 0f;
                    text.AppendLine($"btn[{i}] x={fb.PadCenterX(i):F2}m {(fb.IsOccupied(i) ? "OCC" : "off")} {(fb.IsArmed(i) ? "armed" : "disarmed")} → {target} dwell={dwell:F2}");
                }
            }

            var points = pointers != null ? pointers.ScreenPoints : null;
            if (points != null)
                for (int i = 0; i < points.Count; i++)
                    text.AppendLine($"pointer[{i}]: ({points[i].x:F0}, {points[i].y:F0})");

            Slide slide = controller.CurrentSlide;
            if (slide != null)
            {
                foreach (SlideHotspot hotspot in slide.Hotspots)
                {
                    float minDist = float.PositiveInfinity;
                    if (points != null)
                        for (int i = 0; i < points.Count; i++)
                            minDist = Mathf.Min(minDist, Vector2.Distance(points[i], hotspot.ScreenPoint));
                    Vector2 p = hotspot.ScreenPoint;
                    string dist = float.IsPositiveInfinity(minDist) ? "-" : minDist.ToString("F0");
                    text.AppendLine($"{hotspot.name} [{hotspot.action}]: pt=({p.x:F0}, {p.y:F0}) r={hotspot.ScreenRadius:F0} dist={dist} dwell={hotspot.Dwell01:F2}");
                }
                float auto = slide.AutoAdvanceTimeRemaining;
                if (!float.IsPositiveInfinity(auto))
                    text.AppendLine($"autoAdvance in: {auto:F1}s");
            }

            string s = text.ToString();
            var rect = new Rect(14f, 14f, 1200f, 800f);
            GUI.color = Color.black;
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), s);
            GUI.color = Color.green;
            GUI.Label(rect, s);
            GUI.color = Color.white;
        }
    }
}
