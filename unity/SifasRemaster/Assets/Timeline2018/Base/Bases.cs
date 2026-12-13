// Unity 6 port: package Timeline classes under other names, so Shim/ (assembly UnityEngine.Timeline) can derive from them.
namespace Timeline2018Base
{
    public class TimelineAssetBase : UnityEngine.Timeline.TimelineAsset { }
    public class AnimationTrackBase : UnityEngine.Timeline.AnimationTrack { }
    public class AnimationPlayableAssetBase : UnityEngine.Timeline.AnimationPlayableAsset { }
    public class ActivationTrackBase : UnityEngine.Timeline.ActivationTrack { }
    public class GroupTrackBase : UnityEngine.Timeline.GroupTrack { }
    public class ControlTrackBase : UnityEngine.Timeline.ControlTrack { }
    public class ControlPlayableAssetBase : UnityEngine.Timeline.ControlPlayableAsset { }
    public class AudioTrackBase : UnityEngine.Timeline.AudioTrack { }
    public class AudioPlayableAssetBase : UnityEngine.Timeline.AudioPlayableAsset { }
    public class PlayableTrackBase : UnityEngine.Timeline.PlayableTrack { }
}
