// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using SifasStubTypes;

namespace LLAS.Utils.Timeline
{
    [Serializable] public partial class TimelineAssetBindingInfo : ScriptableObject
    {
        public UnityEngine.Object timelineAsset;
        public List<PlayableAssetBindingInfo> bindingInfos;
        public UnityEngine.Object renderCount;
        public LLAS.Scene.Live.LiveMemberIKReferenceInfo ikInfo;
    }

}
