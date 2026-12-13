using UnityEngine;

// Hand-written defaults for the generated stubs (gen_stubs.py rewrites *.Stubs.cs, so they live in this partial file).
// Unity runs the constructor before deserializing, so a field the asset does not serialize keeps the value set here,
// exactly as the game keeps its ctor value.
namespace LLAS.Components.Members
{
    public partial class SwingBone
    {
        // SwingBone..ctor 0x2C99B90 (serialized fields only)
        public SwingBone()
        {
            boneAxis = new Vector3(-1f, 0f, 0f);                // @0x3C  Vector3(-1, 0, 0)
            radius = 0.02f;                                     // @0x48  0x3CA3D70A
            stiffnessForce = 0.02f;                             // @0x4C  0x3CA3D70A
            dragForce = 1f;                                     // @0x50  0x3F800000
            externalForce = Vector3.zero;                       // @0x54
            lowRotationLimit = new Vector3(0f, -30f, -30f);     // @0x60
            highRotationLimit = new Vector3(0f, 30f, 30f);      // @0x6C
            allwaysViewGizmo = 1; switchGizmo = 1;              // @0x8D/0x8E  sturh 0x101
            switchBoneGizmo = 1;                                // @0x8F
            skirtSafeEnable = 1;                                // @0xEC
            skirtLimitDotMin = -0.975f;                         // @0xF0  0xBF79999A (skirtLimitDotMax @0xF4 stays 0)
            skirtRotDegMax = 30f;                               // @0xF8..0x104 = q0 from 0x56F72B0: (30, 0.02, 0.04, 0.2)
            kneeSpaceOffsetFront = 0.02f;                       // @0xFC
            kneeSpaceOffsetOther = 0.04f;                       // @0x100
            kneeSpaceOffsetForce = 0.2f;                        // @0x104
        }
    }
}
