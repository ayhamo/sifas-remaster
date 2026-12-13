// CUSTOM (user 12-08: "in all random, please increase randomness, it seems to be always same as like random factor is bad"):
// the generator and the no-repeat memory of the remaster's own random choices (Showcase; the deck's Random Costumes, Random
// SIFAS, Random Arcade, the Original Arcade fallback outfits; an arcade-only song's random deck stage).
// Why (notes/overnight/agents_1208/rnd.md): new System.Random() is new Random(Environment.TickCount) in the IL2CPP class
// library (the .NET reference source). That generator's outputs are affine in the seed, so generators seeded a few ms or
// seconds apart give stepping, cycling picks (Random Costumes made one per click), and a launch's first picks follow the
// launch time. Nothing remembered the recent picks either, so the same few came back at once.
// Now:
//  - one UiRandom per feature, seeded once per launch with 128 bits from RandomNumberGenerator (xor a Guid, which is also
//    the fallback); xoshiro128** (Blackman / Vigna); uniform ints by rejection (no modulo bias);
//  - Pick / PickIndex: a shuffle bag per named choice: a value comes back only after every other value of the pool has been
//    picked, and a refilled bag never starts with the value picked last. The pool may change between picks (filters, the
//    current outfit left out): the bag only looks at the values of the pool it is given.
// The memory lives in this process only: nothing goes into settings.json or PlayerPrefs. -originalui hides the custom
// features above; the game's own random choices (UiLoading tips, MvDeckUi centre voice) use a bag too, and keep the game's
// UnityEngine.Random rule with -originalui.
using System;
using System.Collections.Generic;

public sealed class UiRandom
{
    uint s0, s1, s2, s3;
    readonly Dictionary<string, Bag> bags = new Dictionary<string, Bag>();
    class Bag { public readonly HashSet<string> used = new HashSet<string>(); public string last; }

    public UiRandom()
    {
        var b = new byte[16];
        try { using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b); }
        catch (Exception) { }
        var g = Guid.NewGuid().ToByteArray();
        for (int i = 0; i < 16; i++) b[i] ^= g[i];
        s0 = BitConverter.ToUInt32(b, 0); s1 = BitConverter.ToUInt32(b, 4); s2 = BitConverter.ToUInt32(b, 8); s3 = BitConverter.ToUInt32(b, 12);
        if ((s0 | s1 | s2 | s3) == 0) s0 = 0x9e3779b9;
    }

    // xoshiro128**
    uint NextU()
    {
        uint r = Rotl(s1 * 5, 7) * 9, t = s1 << 9;
        s2 ^= s0; s3 ^= s1; s1 ^= s2; s0 ^= s3; s2 ^= t; s3 = Rotl(s3, 11);
        return r;
    }
    static uint Rotl(uint x, int k) { return (x << k) | (x >> (32 - k)); }

    // uniform in [0, n): values below 2^32 mod n are drawn again, so every result is equally likely
    public int Next(int n)
    {
        if (n <= 1) return 0;
        uint un = (uint)n, floor = (uint)(0x100000000UL % un);
        uint r; do r = NextU(); while (r < floor);
        return (int)(r % un);
    }

    // Fisher-Yates
    public void Shuffle<T>(IList<T> l) { for (int i = l.Count - 1; i > 0; i--) { int k = Next(i + 1); var t = l[i]; l[i] = l[k]; l[k] = t; } }

    // a shuffle-bag pick among n values whose identities are key(0..n-1); -1 when n == 0
    public int PickIndex(string bag, int n, Func<int, string> key)
    {
        if (n <= 0) return -1;
        var b = BagOf(bag);
        var fresh = new List<int>();
        for (int i = 0; i < n; i++) if (!b.used.Contains(key(i))) fresh.Add(i);
        if (fresh.Count == 0)
        {   // every value of this pool was picked: a new round, which does not start with the last pick
            b.used.Clear();
            for (int i = 0; i < n; i++) if (n == 1 || key(i) != b.last) fresh.Add(i);
            if (fresh.Count == 0) for (int i = 0; i < n; i++) fresh.Add(i);
        }
        int k = fresh[Next(fresh.Count)];
        b.last = key(k); b.used.Add(b.last);
        return k;
    }
    public int PickIndex(string bag, int n) { return PickIndex(bag, n, i => i.ToString()); }
    public T Pick<T>(string bag, IList<T> pool)
    {
        int k = PickIndex(bag, pool.Count, i => Convert.ToString(pool[i], System.Globalization.CultureInfo.InvariantCulture));
        return k < 0 ? default(T) : pool[k];
    }

    // the order bag of the showcase: Used / Mark a value without picking it, Reset starts a new round
    public bool Used(string bag, string key) { return BagOf(bag).used.Contains(key); }
    public void Mark(string bag, string key) { var b = BagOf(bag); b.used.Add(key); b.last = key; }
    public void Reset(string bag) { BagOf(bag).used.Clear(); }

    Bag BagOf(string name) { Bag b; if (!bags.TryGetValue(name, out b)) bags[name] = b = new Bag(); return b; }
}
