"""Read scene.json (sifas_scene.py output) into the clip lists the stage configs use. Times are SIFAS timeline seconds.

A stage config does: scene = scene_map.load(path); then ambient(scene), emissive(scene, "Emissive1"),
coloring(scene, "LED_panel_01"), particle_events(scene, mapping, ...). Tracks are found by their last path parts under
/StageEffect/<difficulty>/ (Expert by default).
"""
import json


def load(path, difficulty="Expert"):
    d = json.load(open(path))
    d["prefix"] = "/StageEffect/%s/" % difficulty
    return d


def clips(scene, name):
    """Clips of the stage track whose path ends with name (e.g. "Ambient/MainStage", "LED_panel_01")."""
    hits = [p for p in scene["tracks"] if p.startswith(scene["prefix"]) and p.endswith("/" + name)]
    assert len(hits) == 1, (name, hits)
    return scene["tracks"][hits[0]]["clips"]


def rgb(c):
    return (c["r"], c["g"], c["b"])


def ambient(scene, track="Ambient/MainStage"):
    """LiveStageAmbientClip -> [(start, duration, amount)]: the stage is blended towards color.rgb by color.a."""
    return [(c["start"], c["duration"], c["fields"]["color"]["a"]) for c in clips(scene, track)]


def ambient_colours(scene, track="Ambient/MainStage"):
    return [(c["start"], c["duration"], rgb(c["fields"]["color"])) for c in clips(scene, track)]


def emissive(scene, track):
    """LiveStageEmissiveClip -> [(start, duration, (r, g, b), intensity)]."""
    return [(c["start"], c["duration"], rgb(c["fields"]["color"]), c["fields"]["intensity"]) for c in clips(scene, track)]


def coloring(scene, track):
    """LiveColoringClip -> [(start, duration, shift, speed)] (tintColor / textureIndex not used)."""
    return [(c["start"], c["duration"], c["fields"]["shift"], c["fields"]["speed"]) for c in clips(scene, track)]


def flare_phases(scene, track, min_len=0.25, strength=lambda i: i):
    """LiveFlareClip track (Post/Flare1 top glow, Post/Flare2 bottom glow) -> [(start, end, fade_in, (r, g, b),
    strength)]: consecutive clips with the same colour and strength(intensity) merge into one phase; clips shorter than
    min_len are skipped; a phase ends where the next one starts or, when nothing follows at once, at its last clip's
    end. strength 0 = no glow. fade_in = the clip's blend-in (Unity crossfade) or 0."""
    out = []
    for c in clips(scene, track):
        if c["duration"] < min_len:
            continue
        f = c["fields"]; s = round(strength(f["intensity"]), 2)
        col = rgb(f["color"]) if s > 0 else (0, 0, 0)
        key = (tuple(round(x * 255) for x in col), s)
        end = c["start"] + c["duration"]
        if out and out[-1][5] == key and c["start"] <= out[-1][1] + 0.05:
            out[-1][1] = max(out[-1][1], end)
            continue
        if out and c["start"] < out[-1][1]:
            out[-1][1] = c["start"]                   # crossfade: the earlier phase ends where this one starts
        out.append([c["start"], end, max(0.0, c["blend_in"]), key[0], s, key])
    return [(a, b, fi, col, s) for a, b, fi, col, s, _ in out if s > 0]


def prefab_spans(scene):
    """Every CustomControlClip (particle prefab) on the stage Control tracks -> {prefab name: [(start, end)]}."""
    out = {}
    for p, t in scene["tracks"].items():
        if p.startswith(scene["prefix"] + "Control/"):
            for c in t["clips"]:
                if "prefabGameObject" not in c["fields"]:      # animation clips on Control tracks (e.g. so1060)
                    continue
                name = c["fields"]["prefabGameObject"].split(" ", 1)[1].rstrip(">")
                out.setdefault(name, []).append((c["start"], c["start"] + c["duration"]))
    return out


def particle_events(scene, mapping, start, end):
    """mapping = {prefab: [(record type, payload)]}. Each SIFAS prefab clip fires its arcade events for the clip's span;
    spans of one event that touch are merged. A clip starting at 0 is moved to `start` (SIFAS particles are prewarmed,
    so they are already falling when the arcade song starts). Prefabs not in the mapping are reported and skipped."""
    spans = {}
    for name, ss in prefab_spans(scene).items():
        if name not in mapping:
            print("scene_map: no arcade effect for", name, ss)
            continue
        for ev in mapping[name]:
            spans.setdefault(ev, []).extend(ss)
    out = []
    for (typ, payload), ss in spans.items():
        merged = []
        for a, b in sorted(ss):
            a = start if a <= 0 else a
            b = min(b, end)
            if merged and a <= merged[-1][1] + 1e-3:
                merged[-1][1] = max(merged[-1][1], b)
            else:
                merged.append([a, b])
        out += [(typ, a, b, payload) for a, b in merged]
    return out


def glow_colour(col, intensity, scale, floor=0.0196):
    """SIFAS emission colour x intensity -> arcade p10 glow. The arcade adds p10 after clamping, so an HDR colour (SIFAS
    2.2 x blue) clips to white-cyan. Keep the hue: normalise to the brightest channel, then cap the level at 1."""
    m = max(col)
    if m <= 0 or intensity <= 0:
        return (floor,) * 3
    level = min(1.0, m * intensity * scale)
    return tuple(max(floor, c / m * level) for c in col)


def member_ambient(scene, member=1):
    """LiveMemberAmbientClip -> [(start, duration, amount)]: the member is blended towards color.rgb by color.a."""
    t = [p for p in scene["tracks"] if p.endswith("/MemberAmbient/Member%d" % member)]
    assert len(t) == 1, t
    return [(c["start"], c["duration"], c["fields"]["color"]["a"]) for c in scene["tracks"][t[0]]["clips"]]
