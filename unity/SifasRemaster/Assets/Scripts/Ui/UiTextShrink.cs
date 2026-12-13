// Port of Jigbox TextViewShrink (dump: TypeDefIndex 17139/17140), both ShrinkCriterionSize modes:
//  - FirstLineWidth (0, CalculateAtFirstLineWidth 0x32BFAD8): when the first line is wider than the rect at the authored font
//    size, the font size goes down until it fits;
//  - AllLineHeight (1, CalculateAtAllLineHeight 0x32BFC7C): the wrapped text's total height must fit the rect height
//    (e.g. LiveMusicSelect DisableMvBtn/Label "This song has no video.").
// CalculateShrinkedFontSize 0x32BF9C4 dispatches on the criterion (vtable +0x168) to the two methods below, ported verbatim:
// a proportional FloorToInt step (one less if it gives the same size, at least 1), or for AllLineHeight a plain -1 step
// while the unwrapped (AllLogicalLine) text fits the height but the wrapped text does not. Measurements use uGUI's
// TextGenerator in place of Jigbox's own line assembly.
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(Text))]
public class UiTextShrink : MonoBehaviour
{
    public int criterion;   // 0 FirstLineWidth, 1 AllLineHeight
    Text text; int baseSize; string lastText; Vector2 lastSize = -Vector2.one;

    void Awake() { text = GetComponent<Text>(); baseSize = text.fontSize; }

    void LateUpdate()
    {
        var r = ((RectTransform)transform).rect;
        if (text.text == lastText && r.size == lastSize) return;
        lastText = text.text; lastSize = r.size;
        if (r.width <= 0 || string.IsNullOrEmpty(lastText)) { text.fontSize = baseSize; return; }
        var gen = new TextGenerator();
        var s = text.GetGenerationSettings(new Vector2(r.width, 0));
        s.scaleFactor = 1;
        // TextView.ShrinkIfNeeded 0x2F245B4 runs once per layout pass with the current size and asks for another pass while
        // the size changes (@0x2F248F0), so the game iterates CalculateShrinkedFontSize until it returns the same size;
        // CheckShrinkByRectTransform 0x2F24A0C restarts from the authored size when the rect changes (as here).
        int size = baseSize, next;
        var first = lastText.Split('\n')[0];
        s.verticalOverflow = VerticalWrapMode.Overflow;
        for (int guard = 0; guard < 256; guard++, size = next)
        {
            s.fontSize = size;
            if (criterion == 1)
            {
                // ShrinkAllLineHeightParameter(size, GetPreferredHeight(AllLine), GetPreferredHeight(AllLogicalLine))
                s.horizontalOverflow = HorizontalWrapMode.Wrap; float all = gen.GetPreferredHeight(lastText, s);
                s.horizontalOverflow = HorizontalWrapMode.Overflow; float logical = gen.GetPreferredHeight(lastText, s);
                next = AllLineHeight(size, all, logical, r.height);
            }
            else
            {
                // ShrinkFirstLineWidthParameter(size, first line's LineRenderingElements.Width 0x2FC98D0, an int)
                s.horizontalOverflow = HorizontalWrapMode.Overflow;
                next = FirstLineWidth(size, Mathf.RoundToInt(gen.GetPreferredWidth(first, s)), r.width);
            }
            if (next == size) break;
        }
        text.fontSize = size;
    }

    // CalculateAtFirstLineWidth 0x32BFAD8
    static int FirstLineWidth(int fontSize, int necessaryWidth, float width)
    {
        if (!(width < necessaryWidth)) return fontSize;
        int n = Mathf.FloorToInt(width / necessaryWidth * fontSize);
        if (n == fontSize) n--;
        return Mathf.Max(n, 1);
    }

    // CalculateAtAllLineHeight 0x32BFC7C
    static int AllLineHeight(int fontSize, float necessaryHeight, float logicalLineHeight, float height)
    {
        if (necessaryHeight <= height) return fontSize;
        if (!(logicalLineHeight > height)) return Mathf.Max(fontSize - 1, 1);
        int n = Mathf.FloorToInt(height / logicalLineHeight * fontSize);
        if (n == fontSize) n--;
        return Mathf.Max(n, 1);
    }
}
