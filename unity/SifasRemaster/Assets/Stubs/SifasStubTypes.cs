// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace SifasStubTypes
{
    [Serializable] public class MemberFaceData
    {
        public LipSyncData lipSync;
        public LLAS.Scene.Live.Components.MemberFacialAnimationDataTable animationTableEye;
        public LLAS.Scene.Live.Components.MemberFacialAnimationDataTable animationTableMouth;
        public byte needsMergingFace;
    }

    [Serializable] public class LipSyncData
    {
        public float weight;
    }

    [Serializable] public class AnimationData
    {
        public int index;
        public int customIndex;
        public int summary;
        public AnimationClip clip;
    }

    [Serializable] public class NodeScaleValue
    {
        public Transform target;
        public Vector3 originValue;
        public Vector3 scaledValue;
    }

    [Serializable] public class MemberColor
    {
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
    }

    [Serializable] public class PlayableAssetBindingInfo
    {
        public string playableAssetPath;
        public string bindObjectPath;
        public string playableAssetTypeName;
        public string bindObjectTypeName;
        public int bindReferenceType;
    }

    [Serializable] public class StageDisplayMaterialReference
    {
        public Material bgMaterial;
        public Material logoMaterial;
    }

    [Serializable] public class MemberEyeSplitScreenSetting
    {
        public byte UseSetting;
        public int Index;
        public float Weight;
    }

    [Serializable] public class MemberGazeSplitScreenSetting
    {
        public byte UseSetting;
        public int Target;
        public float WeightForDirection;
    }

    [Serializable] public class LiveMemberBasicIKEffectorInfo
    {
        public LiveMemberIKInfo ik;
        public string targetPath;
    }

    [Serializable] public class LiveMemberIKInfo
    {
        public int ikType;
        public string ikPath;
        public int ejType;
        public Vector3 offset;
    }

    [Serializable] public class LiveMemberInteractiveIKEffectorInfo
    {
        public List<LiveMemberIKInfo> iks;
    }

    [Serializable] public class LightingScenarioData
    {
        public List<Texture2D> lightmaps;
        public List<Texture2D> lightmapsDir;
        public int lightmapsMode;
        public List<Texture2D> lightmapsShadow;
        public List<SphericalHarmonics> lightProbes;
        public List<RendererInfo> rendererInfos;
    }

    [Serializable] public class SphericalHarmonics
    {
        public List<float> coefficients;
    }

    [Serializable] public class RendererInfo
    {
        public int lightmapIndex;
        public Vector4 lightmapOffsetScale;
        public Renderer renderer;
    }

    [Serializable] public class LiveDisplayCameraTracePattern
    {
        public int traceType;
        public Vector3 cameraOffset;
        public float fieldOfView;
        public LiveDisplayCameraTraceThreshold tracePointInMove;
        public LiveDisplayCameraTraceThreshold tracePointOutMove;
        public Vector2 tracePointSpringStrength;
        public LiveDisplayCameraTraceThreshold cameraInMove;
        public LiveDisplayCameraTraceThreshold cameraOutMove;
        public Vector2 cameraSpringStrength;
    }

    [Serializable] public class LiveDisplayCameraTraceThreshold
    {
        public float distXZ;
        public float maxY;
        public float minY;
    }

}
