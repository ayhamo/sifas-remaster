// Port of LLAS.Components.UI.ProductOutline (CreateOutlineVertices @0x2779734) on Jigbox.Components.Outline (ModifyMesh @0x2F0DADC):
// drawCount copies of the vertex stream, copy i offset by (dist.x * cos(a), dist.y * sin(a)) + offsetPosition with a = 2*pi*i/drawCount,
// in effectColor (Shadow.ApplyShadowZeroAlloc, so the copies render behind the original). Decompile: re/decomp_outline/.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class UiProductOutline : Shadow
{
    public int drawCount = 8;
    public Vector2 offsetPosition;
    static readonly List<UIVertex> stream = new List<UIVertex>();

    public override void ModifyMesh(VertexHelper vh)
    {
        if (!IsActive()) return;
        stream.Clear();
        vh.GetUIVertexStream(stream);
        int n = stream.Count, start = 0;
        if (stream.Capacity < (drawCount + 1) * n) stream.Capacity = (drawCount + 1) * n;
        for (int i = 0; i < drawCount; i++)
        {
            float a = 6.2831855f / drawCount * i;
            ApplyShadowZeroAlloc(stream, effectColor, start, start + n,
                effectDistance.x * Mathf.Cos(a) + offsetPosition.x, effectDistance.y * Mathf.Sin(a) + offsetPosition.y);
            start += n;
        }
        vh.Clear();
        vh.AddUIVertexTriangleStream(stream);
        stream.Clear();
    }
}
