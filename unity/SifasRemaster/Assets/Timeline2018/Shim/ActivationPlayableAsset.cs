// Unity 6 port: the 2018 bundles name UnityEngine.Timeline.ActivationPlayableAsset in assembly UnityEngine.Timeline (see
// ../README.md). The package class is internal, so this is a full copy of it: activation clips carry no data.
using UnityEngine.Playables;

namespace UnityEngine.Timeline
{
    public class ActivationPlayableAsset : PlayableAsset, ITimelineClipAsset
    {
        public ClipCaps clipCaps { get { return ClipCaps.None; } }
        public override Playable CreatePlayable(PlayableGraph graph, GameObject go) { return Playable.Create(graph); }
    }
}
