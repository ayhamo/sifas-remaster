// Player-only (not game logic): -mute keeps the song loaded and playing (so the MV runs on the same audio-synced clock as
// normal playback) but silences all output (AudioListener.volume = 0). For running several instances side by side.
using System;
using UnityEngine;

public static class MuteArg
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Apply()
    {
        if (Array.IndexOf(CmdArgs.All, "-mute") < 0) return;
        AudioListener.volume = 0f;
        Debug.Log("[MV] muted (-mute)");
    }
}
