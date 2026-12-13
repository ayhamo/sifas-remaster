// Player-only (not game logic): -winpos X:Y moves the window's top-left corner to screen pixel (X, Y), so several instances
// can be tiled (e.g. four 1024x576 windows in a 2x2 grid). Windows standalone only; ignored elsewhere and in fullscreen.
using System;
using System.Runtime.InteropServices;
using UnityEngine;

public static class WindowPos
{
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004;
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Apply()
    {
        var args = CmdArgs.All;
        int i = Array.IndexOf(args, "-winpos");
        if (i < 0 || i + 1 >= args.Length) return;
        var p = args[i + 1].Split(':'); int x, y;
        if (p.Length != 2 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y)) return;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        var h = GetActiveWindow();
        if (h != IntPtr.Zero) SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
        Debug.Log("[MV] window moved to " + x + "," + y);
#endif
    }
}
