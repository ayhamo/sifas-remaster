// CUSTOM: the member rim light under a camera that is not the SIFAS timeline camera (the arcade camera, ArcCam; Free orbit,
// Follow member and Fixed, CameraModes). SIFAS sets the member rim (colour, strength, sharpness, direction) per SIFAS shot,
// tuned for its own camera. Seen from another camera it blows out on close and high / low views: white streaks along legs,
// arms and skirts (arcade camera 2026-11-13, notes/arcade_test/dance_camera.md "Rim light under the arcade camera"; Free orbit
// on 10036 at 1:36, notes/arcade_coverage/nobrand_136/NOTES.md). The strength is scaled by 0.45 (-arcrimk) and down to 0.35x
// more for members closer than 1.2 m.
// One instance per owner: ArcCam holds the values of each arcade shot's first frame (Hold with a new shot index); CameraModes
// (no arcade camera) has no shots of its own and follows what LiveEffects writes (Follow). Release puts the SIFAS values back.
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class MemberRimLimit
{
    // property ids (user 12-09 audit, frame.md item 5: the rim values are read and written for every member each frame)
    static readonly int IdRimC = Shader.PropertyToID("_RimlightColor"), IdRimI = Shader.PropertyToID("_RimglightIntensity"),
        IdRimP = Shader.PropertyToID("_RimglightPower"), IdRimD = Shader.PropertyToID("_RimlightDirection"), IdStencil = Shader.PropertyToID("_OutlineStencilComp");
    class RimHold { public Material m; public List<Renderer> rs = new List<Renderer>(); public Color c; public float i, p, wi = float.NaN; public Vector4 dir; }   // wi: the intensity written last
    List<RimHold> rims; int heldShot = -1;
    static float rimK = -1f;

    // shot: the owner's shot index (a new value takes the SIFAS rim afresh); follow: take each material LiveEffects wrote this
    // frame (one it left alone still has this limit's scaled write: kept). diag: -arcdiag log prefix of a new shot, or null.
    public void Apply(Camera cam, int shot, bool follow, string diag)
    {
        if (cam == null) return;
        if (rimK < 0) { float v; rimK = float.TryParse(ArcDance.Arg("-arcrimk") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0.45f; }   // 0.45: picked from sheets/work/rim_k.png (1 = held SIFAS strength)
        if (rims == null)
        {
            var map = new Dictionary<Material, RimHold>();
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.InstanceID))
            {
                if (!(r is SkinnedMeshRenderer) && r.GetComponentInParent<MemberFacial>() == null) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || !m.HasProperty("_RimglightIntensity")) continue;
                    RimHold h; if (!map.TryGetValue(m, out h)) map[m] = h = new RimHold { m = m };
                    h.rs.Add(r);
                }
            }
            rims = map.Values.ToList();
            Debug.Log("[ARC] rim hold: " + rims.Count + " materials");
        }
        if (shot != heldShot)
        {   // first frame of a shot: take what the SIFAS timeline just wrote (LiveEffects.LateUpdate runs before this).
            // Known path dependence (audit 2026-11-30 #7, accepted): after a seek into the middle of an arcade shot this is the
            // SIFAS rim of the seek time, not of the shot's first frame, until the next cut. The hold is the player's own choice
            // (no arcade rim to copy), and the SIFAS value at another time is not at hand: LiveEffects mixes the clips the
            // director weighs now and its rim mixer keeps colour / power / direction from earlier frames, so it is no function
            // of the time either.
            heldShot = shot;
            if (diag != null && ArcDance.Arg("-arcdiag") != null) Debug.Log("[ARCRIM] " + diag + " " + string.Join(" ", rims.Select(h => h.m.name.Split(' ')[0] + "=" + h.m.GetFloat("_RimglightIntensity").ToString("F2") + "/" + h.m.GetFloat("_RimglightPower").ToString("F1")).ToArray()));
            foreach (var h in rims)
            { if (h.m == null) continue; h.c = h.m.GetColor(IdRimC); h.i = h.m.GetFloat(IdRimI); h.p = h.m.GetFloat(IdRimP); h.dir = h.m.GetVector(IdRimD); }
        }
        else if (follow)
        {
            foreach (var h in rims)
            {
                if (h.m == null) continue;
                float i = h.m.GetFloat(IdRimI);
                if (i == h.wi && h.m.GetColor(IdRimC) == h.c) continue;
                h.c = h.m.GetColor(IdRimC); h.i = i; h.p = h.m.GetFloat(IdRimP); h.dir = h.m.GetVector(IdRimD);
            }
        }
        foreach (var h in rims)
        {
            if (h.m == null) continue;
            float dist = float.MaxValue;
            foreach (var r in h.rs) if (r != null && r.enabled && r.gameObject.activeInHierarchy) dist = Mathf.Min(dist, Vector3.Distance(cam.transform.position, r.bounds.center));
            float k = dist == float.MaxValue ? 1f : Mathf.Lerp(0.35f, 1f, Mathf.InverseLerp(1.2f, 4f, dist));
            k *= rimK;
            h.m.SetColor(IdRimC, h.c); h.m.SetFloat(IdRimP, h.p); h.m.SetVector(IdRimD, h.dir);
            h.m.SetFloat(IdRimI, h.i * k); h.m.SetFloat(IdStencil, h.i * k > 0 ? 3f : 8f); h.wi = h.i * k;
        }
    }

    // back to the SIFAS camera: every material still carrying this limit's write gets the SIFAS strength back (one LiveEffects
    // wrote since is left alone); the next Apply takes the rim afresh
    public void Release()
    {
        heldShot = -1;
        if (rims == null) return;
        foreach (var h in rims)
        {
            if (h.m == null || float.IsNaN(h.wi) || h.m.GetFloat("_RimglightIntensity") != h.wi) continue;
            h.m.SetFloat("_RimglightIntensity", h.i); h.m.SetFloat("_OutlineStencilComp", h.i > 0 ? 3f : 8f); h.wi = float.NaN;
        }
    }
}
