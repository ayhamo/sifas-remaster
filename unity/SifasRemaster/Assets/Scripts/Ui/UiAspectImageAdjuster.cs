// Spec: library/ui_probe/aspect_fit.md (AspectImageAdjuster.Adjust 0x2C2BC60, ImageAdjustPreset.GetOffset 0x242F598, BackgroundAdjustPreset cctor 0x2C2D2A0).
using UnityEngine;
using UnityEngine.EventSystems;

// Port of LLAS.Components.UI.AspectImageAdjuster (TypeDefIndex 15162), ImageType.Background only,
// with ImageAdjustPreset.GetOffset (RVA 0x242F598) + BackgroundAdjustPreset tables (cctor RVA 0x2C2D2A0).
[ExecuteInEditMode, DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
public class UiAspectImageAdjuster : UIBehaviour
{
    [SerializeField] bool resizeParentChanged = true;   // field 0x1C
    RectTransform rectTransform;                        // field 0x20 (lazy cache)
    bool isUpdateRect;                                  // field 0x28

    // ImageAdjustPreset..cctor @ 0x243002C (metadata blob 0xA135C5)
    static readonly float[] SampleAspect = {
        Bits(0x40155554), Bits(0x400A94D1), Bits(0x40000000), Bits(0x3FE38E32), Bits(0x3FAAAAA8) };
    const float BaseWidth = 2048f, BaseHeight = 1024f;
    static readonly float NoneMarginTolerance = Bits(0x3A83126F); // 0.001
    const int IndexMaxAspect = 0, IndexMinAspect = 4;

    // BackgroundAdjustPreset..cctor @ 0x2C2D2A0
    static readonly Vector2[] SampleOffsetMin = {
        new Vector2(0f, -146f), new Vector2(0f, -78f), new Vector2(0f, 0f),
        new Vector2(-114f, 0f), new Vector2(-341f, 0f) };
    static readonly Vector2[] SampleOffsetMax = {
        new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
        new Vector2(114f, 0f), new Vector2(341f, 0f) };
    static readonly Vector2[] SampleViewSize = {
        new Vector2(2048f, 878f), new Vector2(2048f, 946f), new Vector2(2048f, 1024f),
        new Vector2(1820f, 1024f), new Vector2(1366f, 1024f) };

    static float Bits(uint u) { return System.BitConverter.ToSingle(System.BitConverter.GetBytes(u), 0); }

    // get_RectTransform @ 0x2C2BA7C
    RectTransform RT { get { if (rectTransform == null) rectTransform = transform as RectTransform; return rectTransform; } }

    public bool ResizeParentChanged { get { return resizeParentChanged; } set { resizeParentChanged = value; } } // 0x2C2BA70

    // OnEnable @ 0x2C2BB28
    protected override void OnEnable() { base.OnEnable(); Adjust(); }

    // OnTransformParentChanged @ 0x2C2BB5C (no base call, no direct Adjust; the size change re-triggers it)
    protected override void OnTransformParentChanged()
    {
        if (resizeParentChanged && rectTransform != null) rectTransform.sizeDelta = Vector2.zero;
    }

    // OnRectTransformDimensionsChange @ 0x2C2BC44
    protected override void OnRectTransformDimensionsChange() { if (!isUpdateRect) Adjust(); }

    // Adjust @ 0x2C2BC60
    protected virtual void Adjust()
    {
        if (!isActiveAndEnabled) return;
        isUpdateRect = true;
        var rt = RT;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        var parent = rt.parent as RectTransform;
        if (parent != null && parent.rect.width > 0f && parent.rect.height > 0f)
        {
            Vector2 oMin, oMax, view;
            GetOffset(parent.rect.width / parent.rect.height, out oMin, out oMax, out view);
            Vector2 size = parent.rect.size;
            Vector2 ratio = new Vector2(size.x / view.x, size.y / view.y);   // Vector2 / Vector2
            rt.offsetMin = new Vector2(oMin.x * ratio.x, oMin.y * ratio.y);  // Vector2 * Vector2
            rt.offsetMax = new Vector2(oMax.x * ratio.x, oMax.y * ratio.y);
        }
        isUpdateRect = false;
    }

    // ImageAdjustPreset.GetOffset @ 0x242F598
    public static void GetOffset(float aspect, out Vector2 offsetMin, out Vector2 offsetMax, out Vector2 viewSize)
    {
        offsetMin = offsetMax = viewSize = Vector2.zero;
        if (SampleAspect[IndexMaxAspect] <= aspect)
        {
            int k = IndexMaxAspect;
            float s = SampleAspect[k];
            offsetMin.x = SampleOffsetMin[k].x;
            offsetMax.x = SampleOffsetMax[k].x;
            viewSize.x = SampleViewSize[k].x;
            viewSize.y = SampleViewSize[k].y / (aspect / s);
            float d = BaseHeight - SampleViewSize[k].y, a, b;
            if (d <= NoneMarginTolerance) { a = 0f; b = 0f; }
            else { a = SampleOffsetMin[k].y / d; b = SampleOffsetMax[k].y / d; }
            float e = BaseHeight - viewSize.y;
            offsetMin.y = a * e;
            offsetMax.y = b * e;
            return;
        }
        int i = 0;
        for (; ; i++)
        {
            if (i + 1 > IndexMinAspect)
            {
                int k = IndexMinAspect;
                float s = SampleAspect[k];
                offsetMin.y = SampleOffsetMin[k].y;
                offsetMax.y = SampleOffsetMax[k].y;
                viewSize.y = SampleViewSize[k].y;
                viewSize.x = (aspect / s) * SampleViewSize[k].x;
                float d = BaseWidth - SampleViewSize[k].x, a, b;
                if (d <= NoneMarginTolerance) { a = 0f; b = 0f; }
                else { a = SampleOffsetMin[k].x / d; b = SampleOffsetMax[k].x / d; }
                float e = BaseWidth - viewSize.x;
                offsetMin.x = a * e;
                offsetMax.x = b * e;
                return;
            }
            if (SampleAspect[i + 1] <= aspect) break;
        }
        int j = i + 1;
        float t = (aspect - SampleAspect[j]) / (SampleAspect[i] - SampleAspect[j]);
        offsetMin = Vector2.Lerp(SampleOffsetMin[j], SampleOffsetMin[i], t);
        offsetMax = Vector2.Lerp(SampleOffsetMax[j], SampleOffsetMax[i], t);
        viewSize  = Vector2.Lerp(SampleViewSize[j],  SampleViewSize[i],  t);
    }
}
