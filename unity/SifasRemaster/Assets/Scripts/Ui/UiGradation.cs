// Port of Jigbox.Components.Gradation (decompile re/decomp_grad/Gradation.c):
//  ModifyMesh 326DCB0: GetUIVertexStream -> CalculateRange -> ModifyVertices -> Clear -> AddUIVertexTriangleStream.
//  CalculateRange 326E094: rangeByVertices ? min/max of the vertex positions : graphic.rectTransform.rect; direction Up/Down (< 2)
//    uses y (yMin, yMax), Left/Right uses x.
//  GetRate 326E418: Up (y-min)/len, Down 1-(y-min)/len, Left 1-(x-min)/len, Right (x-min)/len.
//  ModifyVertices 326DDF8: color = GetColor(vertex color, Color.Lerp(startColor, endColor, rate)).
//  GetColor 326E574: type None -> the composition colour, Additive -> ColorAdditive(v, ConvertAdditive(c)),
//    Multiple -> ColorMultiply(v, ConvertMultiply(c)). Only None is used by the ported prefabs; the others fall back to None.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class UiGradation : BaseMeshEffect
{
    public int direction = 1;          // GradationEffectDirection: Up 0, Down 1, Left 2, Right 3
    public int type;                   // ColorEffectType: None 0, Additive 1, Multiple 2
    public bool rangeByVertices;
    public Color startColor = Color.white, endColor = Color.white;
    static readonly List<UIVertex> stream = new List<UIVertex>();
    float min, max;

    public Color StartColor { get { return startColor; } set { startColor = value; Dirty(); } }
    public Color EndColor { get { return endColor; } set { endColor = value; Dirty(); } }
    void Dirty() { if (graphic != null) graphic.SetVerticesDirty(); }

    public override void ModifyMesh(VertexHelper vh)
    {
        if (!IsActive()) return;
        stream.Clear();
        vh.GetUIVertexStream(stream);
        CalculateRange();
        for (int i = 0; i < stream.Count; i++)
        {
            var v = stream[i];
            v.color = GetColor(v.color, Color.Lerp(startColor, endColor, GetRate(v.position)));
            stream[i] = v;
        }
        vh.Clear();
        vh.AddUIVertexTriangleStream(stream);
        stream.Clear();
    }

    void CalculateRange()
    {
        bool vertical = direction < 2;
        if (!rangeByVertices)
        {
            var r = graphic.rectTransform.rect;
            min = vertical ? r.yMin : r.xMin; max = vertical ? r.yMax : r.xMax;
            return;
        }
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = -float.MaxValue, y1 = -float.MaxValue;
        foreach (var v in stream)
        {
            x0 = Mathf.Min(x0, v.position.x); y0 = Mathf.Min(y0, v.position.y);
            x1 = Mathf.Max(x1, v.position.x); y1 = Mathf.Max(y1, v.position.y);
        }
        min = vertical ? y0 : x0; max = vertical ? y1 : x1;
    }

    float GetRate(Vector3 p)
    {
        float len = max - min;
        switch (direction)
        {
            case 0: return (p.y - min) / len;
            case 1: return 1f - (p.y - min) / len;
            case 2: return 1f - (p.x - min) / len;
            case 3: return (p.x - min) / len;
        }
        return 0f;
    }

    Color GetColor(Color vertex, Color comp) { return comp; }
}
