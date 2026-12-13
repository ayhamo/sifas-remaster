// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Scene.Live
{
    [Serializable] public partial class LiveBaseLightClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int ambientColorType;
        public Color ambientColor;
        public Color ambientTintColor;
        public int ambientMemberPosition;
        public int rimlightColorType;
        public Color rimlightColor;
        public int rimlightMemberPosition;
        public float rimlightIntensity;
        public float rimlightSharpness;
        public Vector3 rimlightDirection;
    }

    [Serializable] public partial class LiveBaseLightTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveBloomClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public float intensity;
        public float threshold;
        public float softKnee;
        public float radius;
        public byte antiFlicker;
    }

    [Serializable] public partial class LiveBloomTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveCameraOffsetClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int memberPosition;
        public float intensity;
    }

    [Serializable] public partial class LiveCameraOffsetTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveColoringClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int shift;
        public Color tintColor;
        public float speed;
        public int textureIndex;
    }

    [Serializable] public partial class LiveColoringTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveDepthOfFieldClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public float focusDistance;
        public float aperture;
        public float focalLength;
        public int kernelSize;
        public byte useMemberDistance;
        public byte useClosestMember;
        public int memberPosition;
        public int bodyPart;
        public byte useCameraFov;
        public byte antiAura;
        public int cameraAutoDistanceMode;
        public float focusTransitionTime;
    }

    [Serializable] public partial class LiveDepthOfFieldTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveDisplayCameraClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int cullType;
        public int memberId;
        public int traceNode;
        public int traceType;
        public float fieldOfViewOffset;
        public Vector3 cameraPositionOffset;
        public Vector3 tracePositionOffset;
        public Color tintColor;
    }

    [Serializable] public partial class LiveDisplayCameraTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveDisplayClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int materialIndex;
        public Vector2 scrollSpeed;
        public Color ambientColor;
    }

    [Serializable] public partial class LiveDisplayTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveFlareClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
        public Vector2 center;
        public float intensity;
        public float smoothness;
        public float roundness;
        public byte rounded;
    }

    [Serializable] public partial class LiveFlareTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveFlashLightClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color tintColor;
        public int memberPosition;
        public int status;
        public float speed;
    }

    [Serializable] public partial class LiveFlashLightTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberAmbientClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public Color tintColor;
        public int memberPosition;
    }

    [Serializable] public partial class LiveMemberAmbientTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberCullerClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.None; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
    }

    [Serializable] public partial class LiveMemberCullerTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberIKClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public float weight;
    }

    [Serializable] public partial class LiveMemberIKReferenceInfo : ScriptableObject
    {
        public List<LiveMemberBasicIKEffectorInfo> basicEffectorInfoList;
        public List<LiveMemberInteractiveIKEffectorInfo> interactiveEffectorInfoList;
    }

    [Serializable] public partial class LiveMemberIKTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberScalingClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public float intensity;
    }

    [Serializable] public partial class LiveMemberScalingTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberShadowClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int shadowIndex;
        public float shadowScaleX;
        public float shadowScaleZ;
    }

    [Serializable] public partial class LiveMemberShadowTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberSpotLightAreaClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
    }

    [Serializable] public partial class LiveMemberSpotLightAreaTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveMemberSpotLightShaftClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
        public Vector3 scale;
        public float offsetHeight;
        public float smoothTime;
        public int drawObjectIndex;
    }

    [Serializable] public partial class LiveMemberSpotLightShaftTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LivePenlightClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public Vector3 position;
        public Color tintColor;
        public float fogIntensity;
        public List<MemberColor> memberColors;
        public float randomBrightness;
        public int swingMode;
        public float beatLength;
        public float beatOffset;
        public Vector3 randomDelay;
        public Vector4 randomUp;
        public float randomSwingIntensity;
        public float basicYZMoveY;
        public float basicYZMoveZ;
        public float basicYZRotateZ;
        public float basicYZSwingBackZ;
        public float basicYZSwingPowerZ;
        public float growthYZMoveY;
        public float growthYZMoveZ;
        public float growthYZRotateZ;
        public float growthYZSwingBackZ;
        public float growthYZSwingPowerY;
        public float growthYZSwingPowerZ;
        public float growthYZSwingBottomZ;
        public float basicXRotateX;
        public float basicXMoveX;
        public float basicXMoveY;
        public float simpleXZRotateX;
        public float simpleXZRotateZ;
    }

    [Serializable] public partial class LivePenlightTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LivePropAmbientClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public Color tintColor;
        public int memberPosition;
    }

    [Serializable] public partial class LivePropAmbientTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LivePropColoringClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int shift;
        public Color tintColor;
        public float speed;
        public int textureIndex;
    }

    [Serializable] public partial class LivePropColoringTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LivePropRimlightClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
        public float intensity;
        public float sharpness;
        public Vector3 direction;
    }

    [Serializable] public partial class LivePropRimlightTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveRimlightClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
        public float intensity;
        public float sharpness;
        public Vector3 direction;
    }

    [Serializable] public partial class LiveRimlightTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveSplitScreenClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public byte mainCamera;
        public byte subCamera1;
        public Mesh mask1;
        public byte subCamera2;
        public Mesh mask2;
        public byte subCamera3;
        public Mesh mask3;
        public byte subCamera4;
        public Mesh mask4;
    }

    [Serializable] public partial class LiveSplitScreenTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveStageAmbientClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public Color tintColor;
        public Color blendColor;
        public int memberPosition;
    }

    [Serializable] public partial class LiveStageAmbientTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveStageEmissiveClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public int memberPosition;
        public float intensity;
    }

    [Serializable] public partial class LiveStageEmissiveTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class LiveStageSingleAmbientClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int colorSpecifiedType;
        public Color color;
        public Color tintColor;
        public Color blendColor;
        public int memberPosition;
    }

    [Serializable] public partial class LiveStageSingleAmbientTrack : UnityEngine.Timeline.TrackAsset
    {
    }

}
