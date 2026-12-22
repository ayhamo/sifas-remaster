using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The members' shadow on SIFAS outfits (user 12-04: "100% outfit", as the arcade outfits and HD girls receive it in their own
// lighting; notes/arcade_coverage/shadow_tiles/NOTES.md "Shadow plan"). Every SIFAS outfit renderer of the member slots (AS/Member
// programs: the bundle's on OpenGLCore, the SifasD3D translation on D3D11) whose material is the outfit's body material
// ("..._body") is drawn once more after the opaques with MemberShadowRecv.shader (multiply). The head material ("..._head":
// face, eyes, hair, head accessories) is left out, as on Ruby's SIFAS head over an arcade outfit (photo 74); -shadowface 1
// (TEST) includes it. It stays out (12-08): with it the hair shadows the whole hair mass (layered strands a few mm apart, 20-40 %
// darker) and the bangs lay streaks over eyes and cheeks; these are real occlusions, so the normal offset does not remove them
// (notes/overnight/agents_1208/shd.md item 4).
//   arcade stage (ArcStageModel.Built, ArcShadow attached): the arcade map, the stage's character rig;
//   SIFAS stage, Look > Shadows Real (RealShadows on): the members-only arcade map RealShadows makes (ArcShadow.AttachLight,
//                  since 12-04); Unity's screen-space mask when that map could not be made; ShadowRig's rig;
//   otherwise (Game on a SIFAS stage, -originalui): nothing drawn.
// Cost: one draw per body renderer and member (about 9 a song), plus one screen copy of the mask on SIFAS stages.
[DefaultExecutionOrder(3200)]   // after ArcShadow (3100) and RealShadows (1001)
public class MemberShadowRecv : MonoBehaviour
{
    Transform members; Material mat, matOff; CommandBuffer cb, maskCb; Camera cam; Light maskLight; RenderTexture mask;
    readonly List<Renderer> rends = new List<Renderer>(); readonly List<int> subs = new List<int>(); readonly List<bool> cullOff = new List<bool>();   // one entry a drawn submesh
    float nextScan; int mode = -1; string rigFor; bool face = CmdArgs.Value("-shadowface") == "1";
    static readonly int MaskId = Shader.PropertyToID("_MsrMask"), ModeId = Shader.PropertyToID("_MsrMode"), NOffId = Shader.PropertyToID("_MsrNOff");
    // the receiving point moves along the normal by nOff map texels (_ArcShTexel) before the lookup, so a surface no longer
    // shadows itself through its own depth at grazing angles (grey streaks along arms and legs, 12-08: 10011 60-75 s,
    // notes/overnight/agents_1208/shd.md). Every member shadows her own outfit too, as the arcade members shadow themselves
    // (castId 0, traced).
    const float nOff = 4f;

    public static void Attach(GameObject host, Transform live)
    {
        if (MvSettings.OriginalUi) return;
        var m = live != null ? live.Find("Members") : null;
        var sh = Resources.Load<Shader>("Shaders/MemberShadowRecv");
        if (m == null || sh == null || !sh.isSupported) { Debug.LogWarning("[SHADOWS] outfit receive: no members or shader unsupported"); return; }
        var c = host.AddComponent<MemberShadowRecv>();
        c.members = m;
        c.mat = new Material(sh) { hideFlags = HideFlags.DontSave }; c.mat.SetFloat("_CullMode", 2f);
        c.matOff = new Material(sh) { hideFlags = HideFlags.DontSave }; c.matOff.SetFloat("_CullMode", 0f);
        c.cb = new CommandBuffer { name = "MemberShadowRecv" };
        c.maskCb = new CommandBuffer { name = "MemberShadowMask" };
    }

    // a material the layer redraws: AS/Member (the bundle program or the SifasD3D translation) with the outfit's body material,
    // or the head with -shadowface 1
    static bool Want(Material m, bool face)
    {
        if (m == null || m.shader == null) return false;
        var s = m.shader.name;
        if (s != "AS/Member" && !s.EndsWith("AS/Member/Main")) return false;
        var n = m.name.ToLowerInvariant();
        return n.Contains("_body") || (face && n.Contains("_head"));
    }

    // only the submeshes whose own material is wanted (before, a renderer with one body slot had every submesh redrawn: CODEBASE
    // audit 12-05 Part 2 #6). Unity draws material k with submesh k; a material past the last submesh draws the last one again.
    void Scan()
    {
        rends.Clear(); subs.Clear(); cullOff.Clear();
        foreach (var r in members.GetComponentsInChildren<Renderer>(true))
        {
            if (!(r is SkinnedMeshRenderer || r is MeshRenderer) || MemberBlobs.IsBlob(r)) continue;
            var mf = r is MeshRenderer ? r.GetComponent<MeshFilter>() : null;
            var mesh = r is SkinnedMeshRenderer sk ? sk.sharedMesh : mf != null ? mf.sharedMesh : null;
            int n = mesh != null ? mesh.subMeshCount : 0;
            if (n == 0) continue;
            var mats = r.sharedMaterials;
            for (int k = 0; k < mats.Length; k++)
                if (Want(mats[k], face)) { rends.Add(r); subs.Add(Mathf.Min(k, n - 1)); cullOff.Add(mats[k].HasProperty("_CullMode") && mats[k].GetFloat("_CullMode") < 0.5f); }
        }
        if (scanLogs < 1) { scanLogs++; Debug.Log("[SHADOWS] outfit receive: " + subs.Count + " submeshes on " + new HashSet<Renderer>(rends).Count + " renderers"); }
    }
    int scanLogs;

    void SetRig(string stage)
    {
        if (stage == rigFor) return;
        rigFor = stage;
        Vector3 a, d0, c0, d1, c1;
        if (!ArcShade.CharRig(stage, out a, out d0, out c0, out d1, out c1)) { a = new Vector3(0.4f, 0.4f, 0.4f); d0 = Vector3.down; c0 = new Vector3(0.6f, 0.6f, 0.6f); d1 = Vector3.down; c1 = Vector3.zero; }
        foreach (var m in new[] { mat, matOff })
        {
            m.SetVector("_MsrAmb", a); m.SetVector("_MsrCol0", c0); m.SetVector("_MsrDir0", d0.normalized);
            m.SetVector("_MsrCol1", c1); m.SetVector("_MsrDir1", d1.sqrMagnitude > 1e-8f ? d1.normalized : Vector3.down);
        }
        Debug.Log("[SHADOWS] outfit receive: rig " + stage + " amb " + a.ToString("F3") + " light 0 " + c0.ToString("F3") + " " + d0.normalized.ToString("F3") + " light 1 " + c1.ToString("F3") + (face ? ", head included (-shadowface 1)" : ", head left out"));
    }

    void LateUpdate()
    {
        if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 1f; Scan(); }
        // SIFAS stage with Real: the arcade map RealShadows makes (ArcShadow.AttachLight) when it exists; Unity's mask only as the
        // fallback (no map made): it holds what is behind a SIFAS member in the depth texture (photos 75-77)
        int m = ArcStageModel.Built ? 2 : RealShadows.ActiveLight != null ? (ArcShadow.Live ? 2 : 1) : 0;
        if (m != mode)
        {
            mode = m;
            Debug.Log("[SHADOWS] outfit receive: " + (m == 2 ? "arcade shadow" : m == 1 ? "Unity shadow (Look > Shadows Real)" : "off") + ", " + rends.Count + " outfit renderers");
        }
        // the mask copy follows RealShadows' light
        var l = m == 1 ? RealShadows.ActiveLight : null;
        if (l != maskLight)
        {
            if (maskLight != null) maskLight.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, maskCb);
            maskLight = l;
            if (maskLight != null) maskLight.AddCommandBuffer(LightEvent.AfterScreenspaceMask, maskCb);
        }
        var c = m == 0 ? null : Camera.main;
        if (c != cam)
        {
            if (cam != null) cam.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, cb);
            cam = c;
            if (cam != null) cam.AddCommandBuffer(CameraEvent.AfterForwardOpaque, cb);
        }
        cb.Clear(); maskCb.Clear();
        if (cam == null || m == 0) return;
        string why;
        SetRig(ShadowRig.StageFor(ArcDance.LiveId, out why));
        if (m == 1)
        {
            int w = Mathf.Max(cam.pixelWidth, 1), h = Mathf.Max(cam.pixelHeight, 1);
            if (mask == null || mask.width != w || mask.height != h)
            {
                if (mask != null) { mask.Release(); Destroy(mask); }
                mask = new RenderTexture(w, h, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear) { name = "MemberShadowMask" };
                mask.Create();
            }
            maskCb.Blit(BuiltinRenderTextureType.CurrentActive, mask);
            cb.SetGlobalTexture(MaskId, mask);
        }
        cb.SetGlobalFloat(ModeId, m);
        int inv = PortCulling.InvisibleLayer;
        cb.SetGlobalFloat(NOffId, nOff);
        for (int k = 0; k < rends.Count; k++)
        {
            var r = rends[k];
            if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || r.gameObject.layer == inv) continue;
            cb.DrawRenderer(r, cullOff[k] ? matOff : mat, subs[k], 0);
        }
    }

    void OnDestroy()
    {
        if (cam != null && cb != null) cam.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, cb);
        if (maskLight != null && maskCb != null) maskLight.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, maskCb);
        cb?.Release(); maskCb?.Release();
        if (mask != null) { mask.Release(); Destroy(mask); }
        if (mat != null) Destroy(mat);
        if (matOff != null) Destroy(matOff);
    }
}
