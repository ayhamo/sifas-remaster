// Port of LLAS.Components.UI.ButtonTransition (TypeDefIndex 15191) with its effects (ButtonTransitionEffectFactory):
//  - PressTransition 0x2C3073C: if enabled and not pressed -> pressed, run the OnPress tweens (InputEventType 0)
//  - ReleaseTransition 0x2C30564 / NoticeAutoUnlock 0x2C30560: if enabled and pressed -> not pressed, run the OnRelease tweens
//  - StartTransition 0x2C309A8 stops the running tweens first (StopTransition 0x2C3078C)
// Effect constants (cctors of Icon/System/ListItem/NonFlashPlateButtonEffect, e.g. SystemButtonEffect 0x238C138; all equal):
//   press  : TweenVector3 localScale (1,1,1) -> (0.95,0.95,0.95), 0.1 s, EasingType EaseOut
//   release: (0.95,0.95,0.95) -> (1,1,1), 0.1 s, EasingType EaseIn
// TweenBase ctor (0x420AA4C) leaves motionType = 0 = Linear, so the easing type has no effect: both tweens are linear.
// PlateButtonEffect (type 2, adds a flash) is not used by the exported screens and is not ported.
// Untraced: Jigbox Movement.followTimeScale default (scaled Time.deltaTime is used here).
using UnityEngine;
using UnityEngine.EventSystems;

public class UiButtonTransition : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
{
    public int transitionType = 1;
    public bool isEnabled = true;
    public Transform target;

    static readonly Vector3 PressBegin = Vector3.one, PressFinal = new Vector3(0.95f, 0.95f, 0.95f);
    const float Duration = 0.1f;

    bool pressed;
    Vector3 from, to; float t = -1;

    void Awake() { if (target == null) target = transform; }

    public void OnPointerDown(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Press(); }
    public void OnPointerUp(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Release(); }

    public void Press()
    {
        if (!isEnabled || pressed || transitionType == 2) return;
        pressed = true; Begin(PressBegin, PressFinal);
    }

    public void Release()
    {
        if (!isEnabled || !pressed) return;
        pressed = false; Begin(PressFinal, PressBegin);
    }

    void Begin(Vector3 a, Vector3 b) { from = a; to = b; t = 0; target.localScale = a; }

    void OnDisable() { if (t >= 0 && target != null) target.localScale = to; t = -1; pressed = false; }

    void Update()
    {
        if (t < 0 || target == null) return;
        t += Time.deltaTime;
        float k = Mathf.Clamp01(t / Duration);
        target.localScale = Vector3.LerpUnclamped(from, to, k);
        if (k >= 1) t = -1;
    }
}
