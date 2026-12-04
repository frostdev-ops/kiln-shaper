#!/usr/bin/env python3
"""Writes src/shaper-wand.gltf: the Shaper Wand, a brass surveyor's rod with an ember crystal held in four prongs.

Weapon conventions (docs/kiln/modding/models.md): metres, the origin at the hand grip, the rod along glTF +Y,
triangles only, one primitive per material. Four glTF materials (Brass, Grip, Band, Ember) become material blocks
with "materials": "gltf" in the cook step, so no game material or base model is needed.

Run: python3 make_model.py   (standard library only; writes src/ next to this file)
"""
import base64
import json
import math
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
SEGMENTS = 16


class Part:
    """Positions, normals, UVs and triangle indices for one material."""

    def __init__(self):
        self.p, self.n, self.uv, self.i = [], [], [], []

    def vertex(self, p, n, uv):
        self.p.append(p)
        self.n.append(n)
        self.uv.append(uv)
        return len(self.p) - 1

    def tri(self, a, b, c):
        self.i += [a, b, c]


def _norm(v):
    l = math.sqrt(sum(c * c for c in v)) or 1.0
    return tuple(c / l for c in v)


def ring_band(part, y0, y1, r0, r1, cap_bottom=False, cap_top=False, v0=0.0, v1=1.0):
    """A cylinder (or cone frustum) from y0 to y1, smooth sides, flat caps when asked. Counter-clockwise from outside."""
    slope = (r0 - r1) / max(y1 - y0, 1e-9)
    lo, hi = [], []
    for s in range(SEGMENTS + 1):
        a = 2 * math.pi * s / SEGMENTS
        c, sn = math.cos(a), math.sin(a)
        n = _norm((c, slope, sn))
        u = s / SEGMENTS
        lo.append(part.vertex((r0 * c, y0, r0 * sn), n, (u, v1)))
        hi.append(part.vertex((r1 * c, y1, r1 * sn), n, (u, v0)))
    for s in range(SEGMENTS):
        part.tri(lo[s], hi[s + 1], lo[s + 1])
        part.tri(lo[s], hi[s], hi[s + 1])
    for y, r, up, cap in ((y0, r0, -1.0, cap_bottom), (y1, r1, 1.0, cap_top)):
        if not cap or r <= 0:
            continue
        centre = part.vertex((0.0, y, 0.0), (0.0, up, 0.0), (0.5, 0.5))
        rim = []
        for s in range(SEGMENTS):
            a = 2 * math.pi * s / SEGMENTS
            rim.append(part.vertex((r * math.cos(a), y, r * math.sin(a)), (0.0, up, 0.0),
                                   (0.5 + 0.5 * math.cos(a), 0.5 + 0.5 * math.sin(a))))
        for s in range(SEGMENTS):
            a, b = rim[s], rim[(s + 1) % SEGMENTS]
            if up > 0:
                part.tri(centre, b, a)
            else:
                part.tri(centre, a, b)


def flat_tri(part, a, b, c):
    """One triangle with its own face normal (counter-clockwise seen from outside)."""
    ab = [b[k] - a[k] for k in range(3)]
    ac = [c[k] - a[k] for k in range(3)]
    n = _norm((ab[1] * ac[2] - ab[2] * ac[1], ab[2] * ac[0] - ab[0] * ac[2], ab[0] * ac[1] - ab[1] * ac[0]))
    i = [part.vertex(a, n, (0, 0)), part.vertex(b, n, (1, 0)), part.vertex(c, n, (0.5, 1))]
    part.tri(*i)


def box(part, centre, half, rot):
    """A box with flat faces, turned by the 3x3 matrix rot (rows), at centre."""
    cx, cy, cz = centre
    corners = []
    for sx in (-1, 1):
        for sy in (-1, 1):
            for sz in (-1, 1):
                v = (sx * half[0], sy * half[1], sz * half[2])
                r = tuple(sum(rot[row][k] * v[k] for k in range(3)) for row in range(3))
                corners.append((cx + r[0], cy + r[1], cz + r[2]))

    def c(sx, sy, sz):
        return corners[(sx > 0) * 4 + (sy > 0) * 2 + (sz > 0)]

    faces = [  # each face counter-clockwise from outside (local axes)
        [c(1, -1, -1), c(1, 1, -1), c(1, 1, 1), c(1, -1, 1)],
        [c(-1, -1, 1), c(-1, 1, 1), c(-1, 1, -1), c(-1, -1, -1)],
        [c(-1, 1, -1), c(-1, 1, 1), c(1, 1, 1), c(1, 1, -1)],
        [c(-1, -1, 1), c(-1, -1, -1), c(1, -1, -1), c(1, -1, 1)],
        [c(-1, -1, 1), c(1, -1, 1), c(1, 1, 1), c(-1, 1, 1)],
        [c(1, -1, -1), c(-1, -1, -1), c(-1, 1, -1), c(1, 1, -1)],
    ]
    for q in faces:
        flat_tri(part, q[0], q[1], q[2])
        flat_tri(part, q[0], q[2], q[3])


def rot_xyz(ax, ay, az):
    cx, sx, cy, sy, cz, sz = math.cos(ax), math.sin(ax), math.cos(ay), math.sin(ay), math.cos(az), math.sin(az)
    rx = [[1, 0, 0], [0, cx, -sx], [0, sx, cx]]
    ry = [[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]]
    rz = [[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]]

    def mul(a, b):
        return [[sum(a[i][k] * b[k][j] for k in range(3)) for j in range(3)] for i in range(3)]

    return mul(rz, mul(ry, rx))


def build():
    brass, grip, band, ember = Part(), Part(), Part(), Part()
    # pommel and the grip's collars
    ring_band(brass, -0.140, -0.120, 0.010, 0.019, cap_bottom=True)
    ring_band(brass, -0.120, -0.105, 0.019, 0.019)
    ring_band(grip, -0.105, 0.105, 0.0165, 0.0165)
    ring_band(brass, 0.105, 0.122, 0.020, 0.020, cap_bottom=True, cap_top=True)
    # the rod: graduated bands like a surveyor's staff
    y, step, r = 0.122, 0.040, 0.0115
    for k in range(8):
        r1 = r - 0.0002
        ring_band(brass if k % 2 == 0 else band, y, y + step, r, r1)
        y, r = y + step, r1
    # the head: a flared collar and four prongs holding the crystal
    ring_band(brass, y, y + 0.020, r, 0.021, cap_top=True)
    top = y + 0.020
    for k in range(4):
        a = math.pi / 4 + k * math.pi / 2
        px, pz = 0.018 * math.cos(a), 0.018 * math.sin(a)
        box(brass, (px, top + 0.030, pz), (0.0028, 0.032, 0.0028), rot_xyz(math.sin(a) * 0.18, 0, -math.cos(a) * 0.18))  # leaning out
    # the ember crystal: a cube standing on a corner
    tilt = math.atan(1 / math.sqrt(2))
    box(ember, (0.0, top + 0.046, 0.0), (0.019, 0.019, 0.019), rot_xyz(tilt, 0, math.pi / 4))
    return [("Brass", brass), ("Grip", grip), ("Band", band), ("Ember", ember)]


def linear(hex_rgb):
    """An sRGB colour (#rrggbb) as glTF's linear factors (the cook writes them back as sRGB tints)."""
    out = []
    for k in (1, 3, 5):
        c = int(hex_rgb[k:k + 2], 16) / 255
        out.append(round(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4, 4))
    return out


MATERIALS = {  # brass and dark graduation bands of a surveyor's rod, a leather grip, an ember crystal (the mod icon's)
    "Brass": {"pbrMetallicRoughness": {"baseColorFactor": linear("#c9a04a") + [1], "metallicFactor": 1.0, "roughnessFactor": 0.35}},
    "Grip": {"pbrMetallicRoughness": {"baseColorFactor": linear("#3b2a1d") + [1], "metallicFactor": 0.0, "roughnessFactor": 0.85}},
    "Band": {"pbrMetallicRoughness": {"baseColorFactor": linear("#1f1c1a") + [1], "metallicFactor": 0.0, "roughnessFactor": 0.6}},
    "Ember": {"pbrMetallicRoughness": {"baseColorFactor": linear("#ff8a3a") + [1], "metallicFactor": 0.0, "roughnessFactor": 0.25},
              "emissiveFactor": linear("#ff6a1a")},
}


def write(path):
    parts = build()
    blob = bytearray()
    views, accessors, prims, materials = [], [], [], []

    def add_view(data, target):
        while len(blob) % 4:
            blob.append(0)
        views.append({"buffer": 0, "byteOffset": len(blob), "byteLength": len(data), "target": target})
        blob.extend(data)
        return len(views) - 1

    def add_accessor(values, comp, kind, target, bounds=False):
        flat = [c for v in values for c in (v if isinstance(v, tuple) else (v,))]
        fmt = {5126: "f", 5123: "H"}[comp]
        view = add_view(struct.pack("<%d%s" % (len(flat), fmt), *flat), target)
        acc = {"bufferView": view, "componentType": comp, "count": len(values), "type": kind}
        if bounds:
            dims = len(values[0])
            acc["min"] = [min(v[d] for v in values) for d in range(dims)]
            acc["max"] = [max(v[d] for v in values) for d in range(dims)]
        accessors.append(acc)
        return len(accessors) - 1

    for name, part in parts:
        assert len(part.p) < 65535 and len(part.i) % 3 == 0
        materials.append(dict(name=name, **MATERIALS[name]))
        prims.append({
            "attributes": {
                "POSITION": add_accessor(part.p, 5126, "VEC3", 34962, bounds=True),
                "NORMAL": add_accessor(part.n, 5126, "VEC3", 34962),
                "TEXCOORD_0": add_accessor(part.uv, 5126, "VEC2", 34962),
            },
            "indices": add_accessor(part.i, 5123, "SCALAR", 34963),
            "material": len(materials) - 1,
            "mode": 4,
        })
    while len(blob) % 4:
        blob.append(0)
    doc = {
        "asset": {"version": "2.0", "generator": "kiln-shaper art/shaper-wand/make_model.py"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"name": "shaper-wand", "mesh": 0}],
        "meshes": [{"name": "shaper-wand", "primitives": prims}],
        "materials": materials,
        "accessors": accessors,
        "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(bytes(blob)).decode()}],
    }
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(doc, f, indent=1)
        f.write("\n")
    tris = sum(len(p.i) // 3 for _, p in parts)
    lo = [min(v[d] for _, p in parts for v in p.p) for d in range(3)]
    hi = [max(v[d] for _, p in parts for v in p.p) for d in range(3)]
    print(f"{path}: {tris} triangles, {sum(len(p.p) for _, p in parts)} vertices, "
          f"bounds {[round(v, 3) for v in lo]} .. {[round(v, 3) for v in hi]} m")


if __name__ == "__main__":
    write(os.path.join(HERE, "src", "shaper-wand.gltf"))
