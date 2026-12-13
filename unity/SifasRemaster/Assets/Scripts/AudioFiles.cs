// Loads a song / preview / voice clip from any audio file the library holds (SifasDownload.AudioPaths): a WAV or OGG through
// UnityWebRequestMultimedia as before, a kept game file (.awb / .hca / chorus.json) decoded on a worker thread and handed to
// Unity with AudioClip.Create. Same use as the web request it replaces: start it, wait for isDone, take Clip() once.
// The clip's file is registered with AudioDeviceWatch (an audio reset unloads run-time clips; it loads them again from it).
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using SifasDownload;

public sealed class AudioLoad : IDisposable
{
    public readonly string path;
    UnityWebRequest req;
    Task<float[]> task; int channels, rate;
    string err;

    AudioLoad(string path) { this.path = path; }

    /// <summary>path: an existing file (AudioPaths.Resolve). Starts loading at once.</summary>
    public static AudioLoad Start(string path)
    {
        var l = new AudioLoad(path);
        if (AudioPaths.Compressed(path))
            l.task = Task.Run(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int ch, r; var pcm = AudioPaths.Decode(path, out ch, out r);
                var f = new float[pcm.Length];
                for (int i = 0; i < pcm.Length; i++) f[i] = pcm[i] / 32768f;   // Unity's own 16-bit PCM -> float scale
                l.channels = ch; l.rate = r;
                Debug.Log("[AUDIO] decoded " + Path.GetFileName(path) + " in " + sw.ElapsedMilliseconds + " ms (" + (pcm.Length / Math.Max(1, ch) / (float)Math.Max(1, r)).ToString("F1") + " s, " + ch + " ch, " + r + " Hz)");
                return f;
            });
        else
        {
            l.req = UnityWebRequestMultimedia.GetAudioClip(MvPlayer.FileUrl(path), path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? AudioType.OGGVORBIS : AudioType.WAV);
            l.req.SendWebRequest();
        }
        return l;
    }

    public bool isDone { get { return task != null ? task.IsCompleted : req == null || req.isDone; } }
    public string error { get { return err; } }

    /// <summary>Main thread, once isDone: the clip (registered for an audio reset), or null (error says why).</summary>
    public AudioClip Clip()
    {
        AudioClip clip = null;
        if (task != null)
        {
            if (task.IsFaulted) err = task.Exception.GetBaseException().Message;
            else if (task.IsCompleted)
            {
                var f = task.Result;
                clip = AudioClip.Create(Path.GetFileNameWithoutExtension(path), f.Length / Math.Max(1, channels), channels, rate, false);
                if (!clip.SetData(f, 0)) { UnityEngine.Object.Destroy(clip); clip = null; err = "SetData failed"; }
            }
            task = null;   // the samples are Unity's now; the array goes with the task
        }
        else if (req != null && req.isDone)
        {
            if (req.result == UnityWebRequest.Result.Success) clip = DownloadHandlerAudioClip.GetContent(req); else err = req.error;
        }
        if (clip != null) AudioDeviceWatch.Origin(clip, path);
        return clip;
    }

    /// <summary>Aborts a web request still running; a decode still running finishes on its thread and is dropped.</summary>
    public void Dispose()
    {
        if (req != null) { if (!req.isDone) req.Abort(); req.Dispose(); req = null; }
        task = null;
    }
}
