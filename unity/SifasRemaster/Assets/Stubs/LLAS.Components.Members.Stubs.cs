// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Components.Members
{
    [Serializable] public partial class BodyPartManager : MonoBehaviour
    {
        public GameObject head;
        public GameObject headAll;
        public LLAS.Components.Members.MemberFace face;
        public GameObject hips;
        public GameObject neck;
        public Animator animator;
        public Material headMaterial;
        public LLAS.Components.Members.SwingBoneManager swingBoneManager;
        public List<UnityEngine.Object> timelineConstraints;
        public UnityEngine.Object attachTable;
    }

    [Serializable] public partial class MemberFace : MonoBehaviour
    {
        public MemberFaceData memberFaceData;
    }

    [Serializable] public partial class ShadowComponent : MonoBehaviour
    {
        public Transform toeL;
        public Transform toeR;
        public Transform shadowL;
        public Transform shadowR;
    }

    [Serializable] public partial class SwingBone : MonoBehaviour
    {
        public short parentIndex;
        public Transform child;
        public short childIndex;
        public LLAS.Components.Members.SwingBone sibling;
        public short siblingIndex;
        public Vector3 boneAxis;
        public float radius;
        public float stiffnessForce;
        public float dragForce;
        public Vector3 externalForce;
        public Vector3 lowRotationLimit;
        public Vector3 highRotationLimit;
        public List<LLAS.Components.Members.SwingCollider> colliders;
        public List<int> colliderIds;
        public uint colliderBits;
        public byte enableLod;
        public byte allwaysViewGizmo;
        public byte switchGizmo;
        public byte switchBoneGizmo;
        public int skirtData;
        public byte skirtSafeEnable;
        public float kneeSpaceOffsetMax;
        public float skirtLimitDotMin;
        public float skirtLimitDotMax;
        public float skirtRotDegMax;
        public float doubleRatio;
        public float kneeSpaceOffsetFront;
        public float kneeSpaceOffsetOther;
        public float kneeSpaceOffsetForce;
    }

    [Serializable] public partial class SwingBoneManager : MonoBehaviour
    {
        public List<LLAS.Components.Members.SwingBone> bones;
        public List<LLAS.Components.Members.SwingBone> lodBones;
        public List<LLAS.Components.Members.SwingCollider> colliders;
        public List<Transform> kneeTransforms;
        public byte enableJob;
        public byte enableLod;
        public byte enableAutoStart;
    }

    [Serializable] public partial class SwingCollider : MonoBehaviour
    {
        public float radius;
        public Vector3 offset;
        public LLAS.Components.Members.SwingCollider sibling;
        public int siblingIndex;
        public byte enableDebug;
    }

}
