// One UI tap sound for every clickable UI element (simplified on purpose, by request: the game picks per-button SEs).
// Sound: CommonSe.NormalTapSe (2) -> SoundDefinition.GetEmbeddedCommonSe 0x2338BCC: cue "se_010_{0:D4}" = se_010_0002, an
// embedded APK sound (assets/Sound/SE/se_010_0002.acb), decoded to library/win/lib/audio/se_010_0002.wav.
// No WAV -> silent. Plays on pointer-down over anything with a click handler (Button, UiRaycastArea targets).
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;

public class UiTapSound : MonoBehaviour
{
    const string Cue = "se_010_0002";
    // Player choice, not the game's: quieter than full scale (the user found it too loud). A menu setting can replace this later.
    public static float Volume = 0.3f;
    static UiTapSound inst;
    AudioSource src;
    readonly List<RaycastResult> hits = new List<RaycastResult>();

    public static void Ensure()
    {
        if (inst != null) return;
        var go = new GameObject("UiTapSound");
        DontDestroyOnLoad(go);
        inst = go.AddComponent<UiTapSound>();
    }

    System.Collections.IEnumerator Start()
    {
        src = gameObject.AddComponent<AudioSource>();
        src.playOnAwake = false;
        src.volume = Volume;
        var wav = SifasDownload.AudioPaths.Resolve(Path.Combine(Path.Combine(Path.Combine(Path.Combine(MvApp.LibraryDir, "win"), "lib"), "audio"), Cue + ".wav"));
        if (wav == null) { Debug.Log("[UI] tap sound: no " + Cue + ".wav, UI taps are silent"); yield break; }
        using (var req = AudioLoad.Start(wav))   // disposed once read (A-18)
        {
            while (!req.isDone) yield return null;
            src.clip = req.Clip();   // registered with AudioDeviceWatch (reloaded after an audio reset)
        }
        Debug.Log("[UI] tap sound " + Cue + (src.clip != null ? " loaded" : " failed"));
    }

    void Update()
    {
        if (src == null || src.clip == null || !Input.GetMouseButtonDown(0) || EventSystem.current == null) return;
        var ev = new PointerEventData(EventSystem.current) { position = Input.mousePosition };
        hits.Clear();
        EventSystem.current.RaycastAll(ev, hits);
        if (hits.Count == 0) return;
        var h = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hits[0].gameObject);
        if (h == null) return;
        var b = h.GetComponent<UnityEngine.UI.Selectable>();
        if (b != null && !b.IsInteractable()) return;
        src.volume = Volume * MvSettings.SeVolume;   // CUSTOM SE volume (1 with -originalui)
        src.PlayOneShot(src.clip);
    }
}
