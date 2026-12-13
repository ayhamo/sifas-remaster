// Port of the song-select carousel: ProductMusicScrollView / ProductMusicScrollModel (ScrollSelectViewBase, vertical loop).
// Spec with RVAs: library/ui_probe/carousel.md. The game's 4064-high content with SlideContent recentring collapses to one
// wrapped float `delta` (model.SelectedCellDelta) plus the selected data index (SelectedCellIndex); the pool of 13 cells keeps fixed
// slots (PositionIndex), slot 6 is the selected one, slot i shows data mod(sel + i - 6, count).
//  - layout (CellPosition 277861C, UpdateCellTransform 2778CD0, CalcCellPositionX 2777A58, CalcCellScale 2777BE0,
//    GetSelectedSpacingOffset 2777C28, GetSelectedSpacingOffsetX 2777E30)
//  - pool rotation (GetIndexOffsetByDelta 2F14524, SwapPositionIndex 2F15180, UpdateSelectedCellIndex 2F14EF0)
//  - tap (ChangeSelectCellOrAdjust 2F1911C, tolerance 3 px), drag release (AdjustPositionIfNeeded 2F189C8: no snap while
//    |v|*2/9 > cellSize), snap (AdjustSelectedCell 2F1AA50 -> ScrollSelectViewTransition 0.2 s Linear), OnAdjustComplete.
//  - inertia: Unity ScrollRect semantics, decelerationRate 0.135.
// The mouse wheel is a port choice (the game has none): one notch = a tap on the neighbour cell.
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class UiCarousel : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
{
    public const float CellSize = 104f, Interval = 106f, Half = 508f;           // cellSize 104 + spacing 2; viewport 1016 / 2
    public const int Pool = 13, Sel = 6;                                         // NecessaryCellCount 2F13EB4; selected slot 2F145F8
    const float Head = 10.8f, Tail = 10.8f, MaxShiftX = 170f, SelLeft = 25f;    // serialized head/tail spacing, maxShiftCellPosX, selectedCellSpacingLeft
    const float SnapDur = 0.2f, VelCoef = 2f / 9f, Decel = 0.135f;
    static readonly AnimationCurve ScaleCurve = new AnimationCurve(
        new Keyframe(0f, 1f, 0f, 0f), new Keyframe(0.191677f, 0.8f, 0f, 0f), new Keyframe(1f, 0.8f, 0f, 0f));

    public RectTransform[] slot = new RectTransform[Pool];
    public int count, selIndex;
    public float delta;
    public Action<int, int> bind;           // (slot, data index)
    public Action<int> onSelect;            // data index, fires during the scroll (OnSelectCell 2F1A318 -> LiveMusicSelectScroll.OnSelect 25CA140)
    public Action onDeselect;               // pool rotation: UpdateSelectedCellIndex 2F14EF0 -> OnDeselectCell 2F1A544 (prev) -> OnDeselect 25CA1C0
    public Action<int> onAdjustComplete;    // data index (OnCompleteAdjust 2F1A744 -> LiveMusicSelectScroll.OnAdjustComplete 25C9F88)
    public bool IsAdjusting { get { return tween != null; } }

    bool dragging; float vel; Coroutine tween; Canvas root;

    void Awake()
    {
        root = GetComponentInParent<Canvas>(); if (root != null) root = root.rootCanvas;
        if (EventSystem.current != null) EventSystem.current.pixelDragThreshold = 3;   // InputProxy tolerance 3
    }

    public static int Mod(int a, int n) { if (n <= 0) return 0; int r = a % n; return r < 0 ? r + n : r; }
    public int DataAt(int s) { return Mod(selIndex + s - Sel, count); }
    public void Rebind() { if (bind != null) for (int i = 0; i < Pool; i++) bind(i, DataAt(i)); }

    // JumpByIndex -> RelayoutByIndex 2F19B18: instant; it ends with OnSelectCell (vtable +0x588 @0x2F1A018) and
    // OnCompleteAdjust (vtable +0x5A8 @0x2F1A02C), so a jump also runs onAdjustComplete (selectedBtn pop + OnAdjustCell)
    public void Jump(int index)
    {
        StopTween(); vel = 0; selIndex = Mod(index, count); delta = 0; Rebind(); Layout();
        if (onSelect != null) onSelect(selIndex);
        Complete();
    }

    public void Move(float m)
    {
        delta += m;
        int k = (int)(Mathf.Sign(delta) * Mathf.Floor(Mathf.Abs(delta) / Interval + 0.5f));
        if (k == 0) return;
        if (onDeselect != null) onDeselect();
        selIndex = Mod(selIndex - k, count); delta -= Interval * k;
        Rebind();
        if (onSelect != null) onSelect(selIndex);
        if (!dragging && tween == null && Mathf.Abs(vel) * VelCoef <= CellSize) Snap();   // OnSelectCell -> AdjustPositionIfNeeded
    }

    // ChangeSelectCellOrAdjust 2F1911C: bring slot s to the centre; a zero distance (fcmp/b.eq @0x2F194D0-0x2F194DC) does
    // nothing: no adjust, no OnAdjustComplete (no pop)
    public void Tap(int s)
    {
        float total = -(Interval * (s - Sel) + delta);
        if (total == 0f) return;
        StartTween(total);
    }
    public void Snap() { StartTween(-delta); }

    void StartTween(float total)
    {
        StopTween(); vel = 0;
        if (Mathf.Abs(total) < 0.01f) { delta = 0; Layout(); Complete(); return; }   // DefaultTolerance 0.01; drop the residue like the tween end
        tween = StartCoroutine(Tween(total));
    }
    void StopTween() { if (tween != null) { StopCoroutine(tween); tween = null; } }

    IEnumerator Tween(float total)
    {
        float done = 0, t = 0;
        while (t < SnapDur)
        {
            yield return null;
            t += Time.deltaTime;
            float target = total * Mathf.Min(t / SnapDur, 1f);   // Linear
            Move(target - done); done = target;
        }
        delta = 0;   // the snap ends on the selected cell; drop the float residue of the per-frame sums so a tap on it is a zero distance
        tween = null;
        Complete();
    }
    void Complete() { if (onAdjustComplete != null) onAdjustComplete(selIndex); }

    float Scale() { return root != null && root.scaleFactor > 0 ? root.scaleFactor : 1f; }

    public void OnBeginDrag(PointerEventData e) { StopTween(); dragging = true; vel = 0; }
    public void OnDrag(PointerEventData e)
    {
        float dy = e.delta.y / Scale();          // finger up = content up = cells up = delta decreases
        Move(-dy);
        float dt = Mathf.Max(Time.unscaledDeltaTime, 1e-4f);
        vel = Mathf.Lerp(vel, -dy / dt, dt * 10f);   // ScrollRect velocity smoothing
    }
    public void OnEndDrag(PointerEventData e)
    {
        dragging = false;
        if (Mathf.Abs(vel) * VelCoef <= CellSize) Snap();   // AdjustPositionIfNeeded
    }
    public void OnScroll(PointerEventData e)
    {
        if (e.scrollDelta.y == 0) return;
        Tap(e.scrollDelta.y > 0 ? Sel - 1 : Sel + 1);
    }

    void Update()
    {
        if (dragging || tween != null || vel == 0) return;
        float dt = Time.unscaledDeltaTime;
        vel *= Mathf.Pow(Decel, dt);
        Move(vel * dt);
        if (tween == null && Mathf.Abs(vel) < 1f) { vel = 0; Snap(); }
    }

    void LateUpdate() { Layout(); }

    public void Layout()
    {
        float d = delta / Interval;
        for (int i = 0; i < Pool; i++)
        {
            if (slot[i] == null) continue;
            float sp = i == Sel ? Mathf.Lerp(0, Tail, d) - Mathf.Lerp(0, Head, -d)
                     : i == Sel - 1 ? -Mathf.Lerp(0, Head, 1 - d)
                     : i == Sel + 1 ? Mathf.Lerp(0, Tail, 1 + d)
                     : i < Sel ? -Head : Tail;
            float dist = Interval * (i - Sel) + delta + sp;          // canvas units below the viewport centre
            float rate = Mathf.Abs(dist) / Half;
            float x = Mathf.Lerp(MaxShiftX, 0, rate) - (i == Sel ? Mathf.Lerp(SelLeft, 0, 2 * Mathf.Abs(d)) : 0);
            float k = ScaleCurve.Evaluate(rate);
            slot[i].anchoredPosition = new Vector2(x, -dist);
            slot[i].localScale = new Vector3(k, k, 1);
        }
    }
}
