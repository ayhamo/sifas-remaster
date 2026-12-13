import json, sys
for fo in sys.argv[1:]:
    j = json.load(open("/a/%s/coll.json" % fo)); print("=====", fo, "missing", j["missing_bones"], "dup", j["duplicate_ids"])
    for c in j["colliders"]:
        p = c.get("params", {})
        ex = ""
        if c["shape"] == "hoop": ex = "x[%s..%s] cone %s rot %s in=%s" % (p["x_min"], p["x_max"], p["cone_deg"], p["rot_deg"], p["inside"]) + (" link %s" % p.get("leg_link") if "leg_link" in p else "") + (" lift %s" % p.get("lift") if "lift" in p else "")
        if c["shape"] == "tri_mesh": ex = "nodes %s tris %s" % (p["node_bone"], p["tris"])
        if c["shape"] == "legs": ex = "flags %s" % c["flags"]["bits"]
        if c["shape"] == "grid_mesh": ex = "rows %d cols %d closed %s raw %s" % (p["rows"], p["cols"], c["flags"]["closed"], p["raw"])
        if c["shape"] == "other": ex = "raw %s" % p["raw"]
        print("  %-3d %-18s %-10s %-9s %-14s bones=%s off=%s r=%s %s" % (c["id"], c["name"], c["class"], c["shape"], c["source"][:14], c["bones"], c["offsets"], c["radii"], ex))
    for l in j["links"]:
        if l["ids"] or l["hands"] or l["bone_masks"] or any(l["flags80"]):
            print("  LINK %-22s type=%x -> %s flags80=%s hands=%s bone_on=%s overrides=%s" % (l["unit"], l["type"], l["colliders"], l["flags80"], l["hands"], l["bone_enable"], sorted({(n, v) for d in l["bone_overrides"].values() for n, v in d.items()})))
