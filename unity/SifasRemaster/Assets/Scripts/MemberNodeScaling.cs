using UnityEngine;

namespace LLAS.Scene.Live.Components
{
    // Per-member body proportions, ported from LiveCoreMemberNodeScaling (Ghidra: re/decomp_nodescale.c).
    // Each NodeScaleValue lerps a bone's localScale / localPosition / localEulerAngles from originValue to scaledValue.
    // The game runs Initialize() + ApplyScale(1) when the member is created (LiveCoreMember.Initialize) and the
    // LiveMemberScaling track drives only the "Move" node with ApplyHeightScale(1 - intensity * weight).
    public partial class LiveCoreMemberNodeScaling
    {
        SifasStubTypes.NodeScaleValue moveScale, movePosition, moveRotation;

        public float HeightScale { get { return heightScale; } }

        // get_MoveScaleValue 0x2F6BA2C: moveScaleValue (0x40) == null || its target == null -> UtilVector.One, else target.localScale.
        public Vector3 MoveScaleValue { get { return moveScale != null && moveScale.target != null ? moveScale.target.localScale : Vector3.one; } }

        static SifasStubTypes.NodeScaleValue FindMove(System.Collections.Generic.List<SifasStubTypes.NodeScaleValue> list)
        {
            if (list != null) foreach (var v in list) if (v != null && v.target != null && v.target.name == "Move") return v;
            return null;
        }

        public void Initialize()
        {
            moveScale = FindMove(scaleValues); movePosition = FindMove(positionValues); moveRotation = FindMove(rotationValues);
        }

        public int ApplyScale(float t = 1f)
        {
            int n = 0;
            if (scaleValues != null) foreach (var v in scaleValues) if (v != null && v.target != null) { v.target.localScale = Vector3.Lerp(v.originValue, v.scaledValue, t); n++; }
            if (positionValues != null) foreach (var v in positionValues) if (v != null && v.target != null) { v.target.localPosition = Vector3.Lerp(v.originValue, v.scaledValue, t); n++; }
            if (rotationValues != null) foreach (var v in rotationValues) if (v != null && v.target != null) { v.target.localEulerAngles = Vector3.Lerp(v.originValue, v.scaledValue, t); n++; }
            return n;
        }

        public void ApplyHeightScale(float t = 1f)
        {
            if (moveScale != null && moveScale.target != null) moveScale.target.localScale = Vector3.Lerp(moveScale.originValue, moveScale.scaledValue, t);
            if (movePosition != null && movePosition.target != null) movePosition.target.localPosition = Vector3.Lerp(movePosition.originValue, movePosition.scaledValue, t);
            if (moveRotation != null && moveRotation.target != null) moveRotation.target.localEulerAngles = Vector3.Lerp(moveRotation.originValue, moveRotation.scaledValue, t);
        }
    }
}
