"""Render one variant in 4 views with bpy 4.2 (Cycles CPU), SIFAS-like look: unlit texture + inverted-hull outline.
Variants:
  sifas         SIFAS ch0001 co0005 (bind A-pose), unlit
  arcade        arcade d004 posed to the SIFAS A-pose, unlit colour map only
  arcade_toon   arcade with its shadow-colour map: colour where N.L > ~0.34 (cel threshold) else _sdw (hair: colour x 0.72),
                key light from front-left-top; still emission only (no specular / _lgt / _spe maps)
  swap          arcade body + outfit, SIFAS hair + face + facial parts moved so SIFAS Head sits on arcade Bip001_Head
Views: front (full body), threequarter (full body, camera 35 deg to the character's left), face (close-up),
       neck (close-up, 3/4, at the neck / collar).
Run: python -I render.py <variant>   (image hdchars-bpy:4.2.0, this folder mounted at /o)"""
import json
import math
import sys

import bpy
from mathutils import Vector

O = "/o"
variant = sys.argv[1]
OUT = f"{O}/renders/raw"

bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.render.engine = "CYCLES"
sc.cycles.device = "CPU"
sc.cycles.samples = 24
sc.cycles.use_denoising = False
sc.cycles.max_bounces = 0
sc.cycles.transparent_max_bounces = 32
sc.view_settings.view_transform = "Standard"
sc.view_settings.look = "None"
world = bpy.data.worlds.new("w")
sc.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (0.32, 0.34, 0.38, 1)


def imp(path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=path)
    return [o for o in bpy.data.objects if o not in before and o.type == "MESH"]


ARC_HEAD_PARTS = ("Honoka_hair", "Honoka_face", "Honoka_eye", "c01_Honoka_snow_acce")  # acce = hair ornament
SIF_HEAD_PARTS = ("Hair", "HeadRose", "Face", "Eye_Around", "Mouth", "LeftEyeWhiteLine", "RightEyeWhiteLine", "Eye")
objs = []
if variant == "sifas":
    objs = imp(f"{O}/sifas/sifas_ch0001_co0005.glb")
elif variant in ("arcade", "arcade_toon"):
    objs = imp(f"{O}/arcade/arcade_d004_posed.glb")
elif variant == "swap":
    arc = imp(f"{O}/arcade/arcade_d004_posed.glb")
    sif = imp(f"{O}/sifas/sifas_ch0001_co0005.glb")
    aj = json.load(open(f"{O}/arcade/arcade_meshes.json"))["joints"]["Bip001_Head"]
    sj = json.load(open(f"{O}/sifas/joints.json"))["Head"]
    d = [a - b for a, b in zip(aj, sj)]  # glTF space
    delta = Vector((d[0], -d[2], d[1]))  # -> Blender Z-up
    for o in arc:
        if o.name.startswith(ARC_HEAD_PARTS):
            bpy.data.objects.remove(o)
    for o in sif:
        if o.name == "Body":
            bpy.data.objects.remove(o)
        else:
            o.location += delta
    objs = [o for o in bpy.data.objects if o.type == "MESH"]
bpy.context.view_layer.update()

meta = json.load(open(f"{O}/arcade/arcade_meshes.json"))["meshes"]


def image_of(mat):
    for n in mat.node_tree.nodes:
        if n.type == "TEX_IMAGE" and n.image:
            return n.image
    return None


def load_img(rel):
    return bpy.data.images.load(f"{O}/arcade/{rel}", check_existing=True)


L = Vector((0.75, -0.45, 0.5)).normalized()  # key light from the character's left side, front, above (Blender space)


def build(mat, obj_name):
    img = image_of(mat)
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    col = tex.outputs["Color"]
    if variant == "arcade_toon":
        info = meta.get(obj_name, {})
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        dot = nt.nodes.new("ShaderNodeVectorMath")
        dot.operation = "DOT_PRODUCT"
        dot.inputs[1].default_value = L
        nt.links.new(geo.outputs["Normal"], dot.inputs[0])
        ramp = nt.nodes.new("ShaderNodeMapRange")
        ramp.inputs["From Min"].default_value = 0.30
        ramp.inputs["From Max"].default_value = 0.38
        nt.links.new(dot.outputs["Value"], ramp.inputs["Value"])
        if info.get("sdw"):
            st = nt.nodes.new("ShaderNodeTexImage")
            st.image = load_img(info["sdw"])
            nt.links.new(nt.nodes.new("ShaderNodeTexCoord").outputs["UV"], st.inputs["Vector"])
            shadow = st.outputs["Color"]
        else:
            mul = nt.nodes.new("ShaderNodeMix")
            mul.data_type = "RGBA"
            mul.blend_type = "MULTIPLY"
            mul.inputs["Factor"].default_value = 1
            mul.inputs[7].default_value = (0.78, 0.7, 0.74, 1)
            nt.links.new(col, mul.inputs[6])
            shadow = mul.outputs[2]
        mix = nt.nodes.new("ShaderNodeMix")
        mix.data_type = "RGBA"
        nt.links.new(ramp.outputs["Result"], mix.inputs["Factor"])
        nt.links.new(shadow, mix.inputs[6])
        nt.links.new(col, mix.inputs[7])
        col = mix.outputs[2]
    em = nt.nodes.new("ShaderNodeEmission")
    nt.links.new(col, em.inputs["Color"])
    # alpha cutout at 0.5 (SIFAS head atlas eyelashes / hair tips; arcade maps are opaque)
    tr = nt.nodes.new("ShaderNodeBsdfTransparent")
    gt = nt.nodes.new("ShaderNodeMath")
    gt.operation = "GREATER_THAN"
    gt.inputs[1].default_value = 0.5
    nt.links.new(tex.outputs["Alpha"], gt.inputs[0])
    mx = nt.nodes.new("ShaderNodeMixShader")
    nt.links.new(gt.outputs[0], mx.inputs[0])
    nt.links.new(tr.outputs[0], mx.inputs[1])
    nt.links.new(em.outputs[0], mx.inputs[2])
    nt.links.new(mx.outputs[0], out.inputs["Surface"])


done = set()
for o in objs:
    for slot in o.material_slots:
        m = slot.material
        if m and m.name not in done:
            build(m, o.name)
            done.add(m.name)

# outline material: hull back faces black, front faces transparent
ol = bpy.data.materials.new("outline")
ol.use_nodes = True
nt = ol.node_tree
nt.nodes.clear()
out = nt.nodes.new("ShaderNodeOutputMaterial")
geo = nt.nodes.new("ShaderNodeNewGeometry")
em = nt.nodes.new("ShaderNodeEmission")
em.inputs["Color"].default_value = (0.09, 0.07, 0.08, 1)
tr = nt.nodes.new("ShaderNodeBsdfTransparent")
mx = nt.nodes.new("ShaderNodeMixShader")
nt.links.new(geo.outputs["Backfacing"], mx.inputs[0])
nt.links.new(em.outputs[0], mx.inputs[1])
nt.links.new(tr.outputs[0], mx.inputs[2])
nt.links.new(mx.outputs[0], out.inputs["Surface"])
hulls = []
for o in objs:
    if not o.name or o.name.startswith(("Honoka_eye", "Eye", "LeftEyeWhite", "RightEyeWhite")):
        continue  # no hull on eyeballs / highlights (SIFAS draws none there either)
    h = o.copy()
    h.data = o.data.copy()
    h.data.materials.clear()
    h.data.materials.append(ol)
    sc.collection.objects.link(h)
    h.data.flip_normals()  # inverted hull: normals inward, pushed outward by the Displace below
    mod = h.modifiers.new("hull", "DISPLACE")
    mod.direction = "NORMAL"
    mod.mid_level = 0
    hulls.append(mod)


def bbox(names):
    pts = []
    for o in bpy.data.objects:
        if o.type == "MESH" and o.name in names:
            pts += [o.matrix_world @ Vector(c) for c in o.bound_box]
    lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return lo, hi


face_name = "Honoka_face" if variant in ("arcade", "arcade_toon") else "Face"
flo, fhi = bbox({face_name})
face_c = (flo + fhi) / 2
cam_data = bpy.data.cameras.new("cam")
cam = bpy.data.objects.new("cam", cam_data)
sc.collection.objects.link(cam)
sc.camera = cam


def shoot(view, target, dist, yaw_deg, lens, res, thick):
    yaw = math.radians(yaw_deg)
    cam_data.lens = lens
    cam.location = target + Vector((math.sin(yaw) * dist, -math.cos(yaw) * dist, 0))
    cam.rotation_euler = (math.radians(90), 0, yaw)
    sc.render.resolution_x, sc.render.resolution_y = res
    for m in hulls:
        m.strength = -thick
    sc.render.filepath = f"{OUT}/{variant}_{view}.png"
    bpy.ops.render.render(write_still=True)


body_target = Vector((0, 0, 0.82))
shoot("front", body_target, 5.2, 0, 85, (720, 1080), 0.0035)
shoot("threequarter", body_target, 5.2, 35, 85, (720, 1080), 0.0035)
shoot("face", face_c + Vector((0, 0, 0.0)), 0.95, 0, 85, (1024, 1024), 0.0011)
neck = face_c + Vector((0, 0, -0.13))
shoot("neck", neck, 0.95, 35, 85, (1024, 1024), 0.0011)
print("face centre", tuple(round(x, 3) for x in face_c), "done", variant)
