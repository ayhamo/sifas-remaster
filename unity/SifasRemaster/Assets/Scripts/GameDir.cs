using System.IO;
using UnityEngine;

// The game folder: where Arcade, ArcadeMV, ArcadeOutfits, ArcadeMembers, ArcadeStages, BakeCache, library and shots sit.
// Windows / Linux player: the executable's folder (Application.dataPath is <folder>/<exe name>_Data). Editor: the project
// folder (dataPath is <project>/Assets). macOS player (12-13): dataPath is <folder>/SifasRemaster.app/Contents, so the
// folder is two levels up, beside the app bundle (data inside the bundle would break its signature and every update).
public static class GameDir
{
    static string root;
    // main thread on first use (Application.dataPath); the cached string after that
    public static string Root
    {
        get
        {
            if (root == null)
            {
                var d = Path.GetDirectoryName(Application.dataPath);
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
                d = Path.GetDirectoryName(d);
#endif
                root = d;
            }
            return root;
        }
    }
}
