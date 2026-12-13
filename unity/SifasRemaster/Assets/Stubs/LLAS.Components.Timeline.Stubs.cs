// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Components.Timeline
{
    [Serializable] public partial class CustomControlClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.ClipIn | ClipCaps.SpeedMultiplier; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public GameObject prefabGameObject;
        public uint particleRandomSeed;
        public byte overwriteRandomSeed;
        public float weight;
        public Vector3 offset;
    }

    [Serializable] public partial class CustomControlTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class MemberCheekClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int cheekType;
        public float intensity;
    }

    [Serializable] public partial class MemberCheekTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class MemberEyeClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int index;
        public float weight;
        public MemberEyeSplitScreenSetting splitScreenSetting;
    }

    [Serializable] public partial class MemberEyeTrack : UnityEngine.Timeline.TrackAsset
    {
        public byte isRinaFacial;
    }

    [Serializable] public partial class MemberGazeClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public int target;
        public float weightForDirection;
        public MemberGazeSplitScreenSetting splitScreenSetting;
    }

    [Serializable] public partial class MemberGazeTrack : UnityEngine.Timeline.TrackAsset
    {
    }

    [Serializable] public partial class MemberLipSyncClip : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.Blending; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }
        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);
        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }
        public string paramName;
        public int index;
        public float weight;
    }

    [Serializable] public partial class MemberLipSyncTrack : UnityEngine.Timeline.TrackAsset
    {
        public byte isRinaFacial;
    }

}
