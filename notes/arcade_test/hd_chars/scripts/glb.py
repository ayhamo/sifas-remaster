"""Minimal glTF 2.0 (.glb) writer: static meshes with position/normal/uv0, optional skin (8 influences as
JOINTS_0/1 + WEIGHTS_0/1), external PNG textures (relative URIs), mesh 'extras' for notes (e.g. morph names)."""
import json
import struct

import numpy as np


class GLB:
    def __init__(self):
        self.bin = bytearray()
        self.j = {"asset": {"version": "2.0", "generator": "hd_chars test"}, "scenes": [{"nodes": []}], "scene": 0,
                  "nodes": [], "meshes": [], "accessors": [], "bufferViews": [], "materials": [], "textures": [],
                  "images": [], "samplers": [{"magFilter": 9729, "minFilter": 9987, "wrapS": 10497, "wrapT": 10497}]}
        self.mat_index = {}

    def _view(self, data: bytes, target=None) -> int:
        while len(self.bin) % 4:
            self.bin.append(0)
        v = {"buffer": 0, "byteOffset": len(self.bin), "byteLength": len(data)}
        if target:
            v["target"] = target
        self.bin += data
        self.j["bufferViews"].append(v)
        return len(self.j["bufferViews"]) - 1

    def accessor(self, arr: np.ndarray, kind: str, target=None, minmax=False) -> int:
        ctype = {np.float32: 5126, np.uint32: 5125, np.uint16: 5123, np.uint8: 5121}[arr.dtype.type]
        a = {"bufferView": self._view(np.ascontiguousarray(arr).tobytes(), target), "componentType": ctype,
             "count": int(arr.shape[0]), "type": kind}
        if minmax:
            a["min"] = arr.min(0).tolist()
            a["max"] = arr.max(0).tolist()
        self.j["accessors"].append(a)
        return len(self.j["accessors"]) - 1

    def material(self, name: str, png: str | None) -> int:
        if name in self.mat_index:
            return self.mat_index[name]
        m = {"name": name, "pbrMetallicRoughness": {"metallicFactor": 0, "roughnessFactor": 1}}
        if png:
            self.j["images"].append({"uri": png})
            self.j["textures"].append({"source": len(self.j["images"]) - 1, "sampler": 0})
            m["pbrMetallicRoughness"]["baseColorTexture"] = {"index": len(self.j["textures"]) - 1}
        self.j["materials"].append(m)
        self.mat_index[name] = len(self.j["materials"]) - 1
        return self.mat_index[name]

    def node(self, name, matrix=None, children=None, root=False, **kw) -> int:
        n = {"name": name, **kw}
        if matrix is not None:
            n["matrix"] = np.asarray(matrix, np.float64).T.reshape(-1).tolist()  # column-major
        if children:
            n["children"] = children
        self.j["nodes"].append(n)
        i = len(self.j["nodes"]) - 1
        if root:
            self.j["scenes"][0]["nodes"].append(i)
        return i

    def mesh(self, name, pos, nrm, uv, tris, mat, skin=None, extras=None) -> int:
        """pos/nrm (n,3) float32, uv (n,2) float32 (glTF convention, v down), tris (m,3) uint32.
        skin = (joints (n,8) uint16, weights (n,8) float32) or None."""
        attrs = {"POSITION": self.accessor(pos.astype(np.float32), "VEC3", 34962, True)}
        if nrm is not None:
            n = nrm.astype(np.float32)
            n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-8)
            attrs["NORMAL"] = self.accessor(n, "VEC3", 34962)
        if uv is not None:
            attrs["TEXCOORD_0"] = self.accessor(uv.astype(np.float32), "VEC2", 34962)
        if skin is not None:
            jnt, wt = skin
            attrs["JOINTS_0"] = self.accessor(jnt[:, :4].astype(np.uint16), "VEC4", 34962)
            attrs["WEIGHTS_0"] = self.accessor(wt[:, :4].astype(np.float32), "VEC4", 34962)
            if jnt.shape[1] > 4 and wt[:, 4:].any():
                attrs["JOINTS_1"] = self.accessor(jnt[:, 4:].astype(np.uint16), "VEC4", 34962)
                attrs["WEIGHTS_1"] = self.accessor(wt[:, 4:].astype(np.float32), "VEC4", 34962)
        prim = {"attributes": attrs, "indices": self.accessor(tris.astype(np.uint32).reshape(-1), "SCALAR", 34963),
                "material": mat}
        m = {"name": name, "primitives": [prim]}
        if extras:
            m["extras"] = extras
        self.j["meshes"].append(m)
        return len(self.j["meshes"]) - 1

    def skin(self, joints: list, ibms: np.ndarray, skeleton=None) -> int:
        acc = self.accessor(np.asarray([m.T.reshape(-1) for m in ibms], np.float32), "MAT4")
        s = {"joints": joints, "inverseBindMatrices": acc}
        if skeleton is not None:
            s["skeleton"] = skeleton
        self.j.setdefault("skins", []).append(s)
        return len(self.j["skins"]) - 1

    def save(self, path: str):
        while len(self.bin) % 4:
            self.bin.append(0)
        self.j["buffers"] = [{"byteLength": len(self.bin)}]
        for k in ("textures", "images", "materials"):
            if not self.j[k]:
                del self.j[k]
        js = json.dumps(self.j).encode()
        js += b" " * (-len(js) % 4)
        with open(path, "wb") as f:
            f.write(struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(js) + 8 + len(self.bin)))
            f.write(struct.pack("<II", len(js), 0x4E4F534A) + js)
            f.write(struct.pack("<II", len(self.bin), 0x004E4942) + bytes(self.bin))
