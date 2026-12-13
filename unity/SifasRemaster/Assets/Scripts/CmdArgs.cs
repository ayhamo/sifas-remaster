// The command line, read once. Environment.GetCommandLineArgs() builds a new string[] (and a managed copy of every
// argument) on each call, and the Arg helpers ran it per frame: ~27 calls per frame during an MV (ArcHd twice per member,
// PostFX, AudioDeviceWatch, ArcCam), audit A-20. Every helper reads this one copy; nothing may write to it.
public static class CmdArgs
{
    public static readonly string[] All = System.Environment.GetCommandLineArgs();

    public static bool Has(string name) { return System.Array.IndexOf(All, name) >= 0; }

    // the argument after name: null when name is absent, "" when it is the last argument
    public static string After(string name) { int i = System.Array.IndexOf(All, name); return i < 0 ? null : i + 1 < All.Length ? All[i + 1] : ""; }

    // the argument after name, null when name is absent or last
    public static string Value(string name) { int i = System.Array.IndexOf(All, name); return i >= 0 && i + 1 < All.Length ? All[i + 1] : null; }
}
