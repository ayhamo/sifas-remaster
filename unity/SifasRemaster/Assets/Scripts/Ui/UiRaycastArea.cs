// Jigbox.Components.RaycastArea: a Graphic that draws nothing and only takes raycasts over its rect
// (the hit area of most ProductButtons / ProductToggles, e.g. the FilterSorterPopup Filter / Sort tabs).
using UnityEngine;
using UnityEngine.UI;

public class UiRaycastArea : Graphic
{
    protected override void OnPopulateMesh(VertexHelper vh) { vh.Clear(); }
}
