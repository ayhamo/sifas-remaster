// Colour variants of SIFAS outfits ("Fashionable Romance[P]", "[B]", "[Y]"): masterdata m_suit_attach (suit_master_id,
// original_suit_master_id, attach_key). Such a suit's m_suit row has the same model_asset_path as its original (all 137 rows,
// harasho aafc7d70 GL masterdata), so the model alone is the original outfit; the colour comes from the model's
// MemberAttachTable (BodyPartManager.attachTable, its own bundle in the model's member_model_dependency closure, e.g.
// ch0001_co0004_attach_materialcolor.asset): the entry whose attachName is the suit's attach_key lists replaceObjects
// { replaceBindName, replaceObject } = the material to change and the texture it takes (ch0001_co0004_body ->
// ch0001_co0004_body_c1, the same for _head). Data checked on every row (notes/reports_1214/suitview.md): one entry per
// table, attachType 1, attachName == attach_key ("c1"), 2 replace objects, each bind name is the name of exactly one
// material of the model AND the name of that material's _MainTex texture (no other texture property carries it), so
// "the material of that name" and "the texture of that name" give the same swap.
// UNTRACED: the game method that applies the table (the IL2CPP dump was deleted on 12-13); what is ported is what the data
// gives, the swap of the texture whose name is the bind name on the material whose name is the bind name.
// The swap is made on the bundle's shared material, before the face merge (it copies BodyPartManager.headMaterial) and
// before anything clones the materials: LiveCoreMemberAmbient / Rimlight keep pointing at the same materials. Every MV
// unloads all bundles (Unload(true)), so the change ends with the MV.
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using LLAS.Components.Members;

public static class SuitAttach
{
    // m_suit_attach suit_master_id -> attach_key (137 rows, ORDER BY suit_master_id)
    static readonly Dictionary<int, string> Keys = new Dictionary<int, string>
    {
        { 100013101, "c1" }, { 100023101, "c1" }, { 100033101, "c1" }, { 100043101, "c1" }, { 100053101, "c1" }, { 100063101, "c1" },
        { 100073101, "c1" }, { 100083101, "c1" }, { 100093101, "c1" }, { 101013101, "c1" }, { 101023101, "c1" }, { 101033101, "c1" },
        { 101043101, "c1" }, { 101053101, "c1" }, { 101063101, "c1" }, { 101073101, "c1" }, { 101083101, "c1" }, { 101093101, "c1" },
        { 200013101, "c1" }, { 200013102, "c1" }, { 200013103, "c1" }, { 200013104, "c1" }, { 200023101, "c1" }, { 200023102, "c1" },
        { 200023103, "c1" }, { 200033102, "c1" }, { 200033103, "c1" }, { 200043101, "c1" }, { 200043102, "c1" }, { 200043103, "c1" },
        { 200053101, "c1" }, { 200053102, "c1" }, { 200053103, "c1" }, { 200063102, "c1" }, { 200063103, "c1" }, { 200073101, "c1" },
        { 200073102, "c1" }, { 200073103, "c1" }, { 200083101, "c1" }, { 200083102, "c1" }, { 200083103, "c1" }, { 200093102, "c1" },
        { 200093103, "c1" }, { 201013101, "c1" }, { 201013102, "c1" }, { 201013103, "c1" }, { 201023101, "c1" }, { 201023102, "c1" },
        { 201023103, "c1" }, { 201033101, "c1" }, { 201033102, "c1" }, { 201033103, "c1" }, { 201043101, "c1" }, { 201043102, "c1" },
        { 201043103, "c1" }, { 201053102, "c1" }, { 201053103, "c1" }, { 201063102, "c1" }, { 201063103, "c1" }, { 201073101, "c1" },
        { 201073102, "c1" }, { 201073103, "c1" }, { 201073104, "c1" }, { 201083102, "c1" }, { 201083103, "c1" }, { 201093101, "c1" },
        { 201093102, "c1" }, { 201093103, "c1" }, { 202013101, "c1" }, { 202013102, "c1" }, { 202013103, "c1" }, { 202013104, "c1" },
        { 202023101, "c1" }, { 202023102, "c1" }, { 202023103, "c1" }, { 202033101, "c1" }, { 202033102, "c1" }, { 202033103, "c1" },
        { 202043102, "c1" }, { 202043103, "c1" }, { 202053101, "c1" }, { 202053102, "c1" }, { 202053103, "c1" }, { 202063102, "c1" },
        { 202063103, "c1" }, { 202073102, "c1" }, { 202073103, "c1" }, { 202083102, "c1" }, { 202083103, "c1" }, { 202093101, "c1" },
        { 202093102, "c1" }, { 202093103, "c1" }, { 202093104, "c1" }, { 202103101, "c1" }, { 202103102, "c1" }, { 202103103, "c1" },
        { 202113101, "c1" }, { 202123101, "c1" }, { 300013102, "c1" }, { 300023102, "c1" }, { 300033102, "c1" }, { 300043102, "c1" },
        { 300053103, "c1" }, { 300063102, "c1" }, { 300063103, "c1" }, { 300073102, "c1" }, { 300073103, "c1" }, { 300083102, "c1" },
        { 300093102, "c1" }, { 300093103, "c1" }, { 301013102, "c1" }, { 301013103, "c1" }, { 301023102, "c1" }, { 301033102, "c1" },
        { 301043102, "c1" }, { 301053102, "c1" }, { 301063103, "c1" }, { 301073102, "c1" }, { 301083101, "c1" }, { 301083102, "c1" },
        { 301093102, "c1" }, { 301093103, "c1" }, { 302013102, "c1" }, { 302013103, "c1" }, { 302023102, "c1" }, { 302023103, "c1" },
        { 302033101, "c1" }, { 302033102, "c1" }, { 302043102, "c1" }, { 302053101, "c1" }, { 302063102, "c1" }, { 302073102, "c1" },
        { 302083102, "c1" }, { 302093103, "c1" }, { 302103101, "c1" }, { 302113101, "c1" }, { 302123101, "c1" },
    };

    public static string KeyOf(int suit) { string k; return Keys.TryGetValue(suit, out k) ? k : null; }

    // Applies the suit's attach to a just instantiated member model (no attach row: nothing). Returns the materials changed.
    public static int Apply(GameObject model, int suit, int position)
    {
        var key = KeyOf(suit);
        if (key == null || model == null) return 0;
        var bpm = model.GetComponentInChildren<BodyPartManager>(true);
        var table = bpm != null ? bpm.attachTable as MemberAttachTable : null;
        if (table == null || table.datas == null)
        { Debug.LogWarning("[SUIT] member " + position + " suit " + suit + ": attach " + key + " but " + model.name + " has no attach table (" + (bpm == null ? "no BodyPartManager" : bpm.attachTable == null ? "attachTable null" : bpm.attachTable.GetType().Name) + "): original colours kept"); return 0; }
        var data = table.datas.FirstOrDefault(d => d != null && d.attachName == key);
        if (data == null || data.replaceObjects == null)
        { Debug.LogWarning("[SUIT] member " + position + " suit " + suit + ": " + table.name + " has no entry " + key + ": original colours kept"); return 0; }
        if (data.attachType != 1) Debug.LogWarning("[SUIT] " + table.name + " " + key + ": attachType " + data.attachType + " (only 1 is in the data)");
        var mats = model.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
        int changed = 0; var parts = new List<string>();
        foreach (var ro in data.replaceObjects)
        {
            var tex = ro != null ? ro.replaceObject as Texture : null;
            if (tex == null) { Debug.LogWarning("[SUIT] " + table.name + " " + key + ": " + (ro != null ? ro.replaceBindName : "null") + " has no texture to put"); continue; }
            int n = 0;
            foreach (var m in mats.Where(x => x.name == ro.replaceBindName))
                foreach (var p in m.GetTexturePropertyNames())
                {
                    var t = m.GetTexture(p);
                    if (t != null && t.name == ro.replaceBindName) { m.SetTexture(p, tex); n++; }
                }
            if (n == 0) Debug.LogWarning("[SUIT] " + table.name + " " + key + ": no material / texture named " + ro.replaceBindName + " on " + model.name);
            changed += n; parts.Add(ro.replaceBindName + " -> " + tex.name + " x" + n);
        }
        Debug.Log("[SUIT] member " + position + " suit " + suit + ": attach " + key + " (" + table.name + "): " + string.Join(", ", parts.ToArray()));
        return changed;
    }
}
