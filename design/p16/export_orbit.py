"""Bake P16-Gen3.blend into the indexed, Z-up millimetre mesh used by Battery Status.

Run Blender in background mode with the .blend open and -P design/p16/export_orbit.py.
The scene changes below are for export only. Never save over the source artwork.
"""
from array import array
from collections import defaultdict
import gzip
import math
from pathlib import Path
import struct
import sys

import bpy
from mathutils import Matrix


DEST = Path(__file__).resolve().parents[2] / "assets/p16/Orbit.bin.gz"
HEADER = struct.Struct("<12I")  # P6D1, vertex/index counts, nine index ranges
VERTEX = struct.Struct("<6f4B")  # world position, split normal, sRGB, material kind
KINDS = {
    "Pack charge • emissive laminate": 1,
    "Pack charge • luminous bead": 2,
    "Pack charge • silkscreen": 3,
    "Pack charge • score": 4,
    "OLED | midnight reflection": 5,
    "Ghost key": 6,
    "White LED": 7,
    "TrackPoint red": 7,
    "TrackPoint | rubber": 7,
    "TrackPoint | grip": 7,
    "Keyboard | legends": 8,
    "Keyboard | function legends": 8,
    "Satin steel": 9,
    "Graphite sheets": 9,
    "Edge highlights": 9,
    "Gold plating": 9,
    "Blackened copper": 9,
}


def color(mat):
    def srgb(v):
        v = min(1.0, max(0.0, v))
        return round(255 * (12.92 * v if v <= .0031308 else 1.055 * v ** (1 / 2.4) - .055))

    return (*map(srgb, mat.diffuse_color[:3]), KINDS.get(mat.name, 0))


def underside(frame):
    # The stills never see the bottom. Add low-relief intake and screw details
    # below the undertray (z=.8), approximated from the ServeTheHome underside photo.
    vertices, faces, materials = [], [], []

    def mark(x, y, z, width, length, mat, steps=4):
        radius = width / 2
        offset = (length - width) / 2
        first = len(vertices)
        for sign in (1, -1):
            for j in range(steps + (offset > 0)):
                angle = math.pi * j / steps
                vertices.append((x + sign * radius * math.cos(angle),
                                 y + sign * (offset + radius * math.sin(angle)), z))
        faces.append(tuple(reversed(range(first, len(vertices)))))
        materials.append(mat)

    for side in (-1, 1):
        for y in (28, 50, 72):
            for i in range(18):
                x = side * 131 + (i - 8.5) * 3.28
                mark(x, y, .73, 1.86, 18.7, 1)
                mark(x, y + .2, .66, 1.48, 18.2, 0)

    screws = [(x, y) for x in (-169, 169) for y in (-110, 112)]
    screws += [(0, 112), (169, -7), (121, -7), (0, -7), (-141, 13)]
    for x, y in screws:
        mark(x, y, .73, 5.7, 5.7, 0, 10)
        mark(x, y, .65, 4.0, 4.0, 1, 10)
        mark(x, y, .55, .85, 2.8, 0)

    mesh = bpy.data.meshes.new("Underside details")
    mesh.from_pydata(vertices, [], faces)
    for name in ("Port interiors", "Graphite sheets"):
        mesh.materials.append(bpy.data.materials[name])
    for polygon, material in zip(mesh.polygons, materials):
        polygon.material_index = material
    mesh.update()
    frame.objects.link(bpy.data.objects.new(mesh.name, mesh))


def rear_lid(lid):
    # Local +X points left when looking at the outside of the opened display.
    # Flip the lettering to face out, and keep it clear of the housing bevel.
    back = (Matrix.Translation((0, 117, 22)) @ Matrix.Rotation(math.radians(73), 4, 'X')
            @ Matrix.Rotation(math.pi, 4, 'Y'))

    def lettering(name, text, x, y, angle, size, material):
        curve = bpy.data.curves.new(name, 'FONT')
        curve.body, curve.size, curve.resolution_u = text, size, 5
        curve.align_x = curve.align_y = 'CENTER'
        obj = bpy.data.objects.new(name, curve)
        lid.objects.link(obj)
        curve.materials.append(bpy.data.materials[material])
        obj.matrix_world = (back @ Matrix.Translation((x, y, 3.63))
                            @ Matrix.Rotation(math.radians(angle), 4, 'Z'))
        return obj

    badge = lettering('Lid inlay', 'ThinkPad', -146, 208, 28, 12.3, 'Graphite sheets')
    badge.data.shear = .14
    led = bpy.data.objects['Red dot'].copy()
    lid.objects.link(led)
    led.matrix_world = (badge.matrix_world @ Matrix.Translation((-8.6, 2.85, .09))
                        @ Matrix.Scale(1.33, 4))
    lettering('Lid maker', 'Lenovo', 172, 26, 90, 7.5, 'Graphite sheets')
    lettering('Lid model', 'P16', 37, 237.5, 0, 3.1, 'Matte black')


def prepare():
    groups = {int(c.name[:2]): c for c in bpy.data.collections if c.name[:2].isdigit()}
    assert set(groups) == set(range(1, 9)), "Expected P16 collections 01–08"
    for c in groups.values():
        c.hide_viewport = c.hide_render = False
    underside(groups[1])
    rear_lid(groups[2])
    bpy.context.view_layer.update()
    for obj in bpy.context.scene.objects:
        obj.hide_viewport = obj.hide_render = False
        obj.hide_set(False)
        for mod in obj.modifiers:
            if mod.type == 'BEVEL':
                mod.segments = 1 if mod.width <= .18 or max(obj.dimensions) < 20 else 2
        if obj.type == 'CURVE':
            obj.data.bevel_resolution = 0 if obj.active_material.name == "Ghost key" else 1
            obj.data.resolution_u = min(obj.data.resolution_u, 6)
    bpy.context.view_layer.update()
    return groups, bpy.context.evaluated_depsgraph_get()


def append_mesh(obj, mesh, group, vertices, indices):
    # Split at normal and material seams even when two corners share a position.
    world = obj.matrix_world
    normal_matrix = world.to_3x3().inverted_safe().transposed()
    reverse = world.to_3x3().determinant() < 0
    positions = [world @ v.co for v in mesh.vertices]
    colors = [color(slot.material) for slot in obj.material_slots]
    normals = mesh.corner_normals
    loops = mesh.loops
    corners = [None] * len(loops)
    mesh.calc_loop_triangles()
    for triangle in mesh.loop_triangles:
        rgba = colors[triangle.material_index]
        target = indices[9 if group == 8 and rgba[3] == 6 else group]
        for i in reversed(triangle.loops) if reverse else triangle.loops:
            if corners[i] is None:
                position = positions[loops[i].vertex_index]
                normal = (normal_matrix @ normals[i].vector).normalized()
                packed = VERTEX.pack(*position, *normal, *rgba)
                corners[i] = vertices.setdefault(packed, len(vertices))
            target.append(corners[i])


def export():
    groups, graph = prepare()
    vertices = {}
    indices = {g: array('I') for g in range(1, 10)}
    for group, collection in sorted(groups.items()):
        for source in sorted(collection.objects, key=lambda ob: ob.name):
            if source.type not in {'MESH', 'FONT', 'CURVE'}:
                continue
            obj = source.evaluated_get(graph)
            mesh = obj.to_mesh()
            try:
                append_mesh(obj, mesh, group, vertices, indices)
            finally:
                obj.to_mesh_clear()

    counts = [len(v) for v in indices.values()]
    for g, ids in indices.items():
        assert ids.itemsize == 4 and len(ids) % 3 == 0 and bool(ids) == (g != 7)
        print(f"Group {g:02}  vertices {len(set(ids)):7}  indices {len(ids):7}  triangles {len(ids)//3:7}")

    palette = defaultdict(set)
    low, high = [math.inf] * 3, [-math.inf] * 3
    for packed in vertices:
        x, y, z, nx, ny, nz, r, g, b, kind = VERTEX.unpack(packed)
        assert .999 < nx*nx + ny*ny + nz*nz < 1.001
        for i, value in enumerate((x, y, z)):
            assert math.isfinite(value)
            low[i], high[i] = min(low[i], value), max(high[i], value)
        palette[kind].add(f"{r:02X}{g:02X}{b:02X}")
    for kind, colors in sorted(palette.items()):
        print(f"Kind {kind}  {' '.join(sorted(colors))}")
    print(f"XYZ bounds: {low} to {high}")

    DEST.parent.mkdir(parents=True, exist_ok=True)
    with DEST.open("wb") as f, gzip.GzipFile(filename="", fileobj=f, mode="wb", mtime=0) as gz:
        gz.write(HEADER.pack(0x31443650, len(vertices), sum(counts), *counts))
        gz.write(b"".join(vertices))
        for ids in indices.values():
            if sys.byteorder != "little":
                ids.byteswap()
            gz.write(ids)
    print(f"{len(vertices)} vertices, {sum(counts)} indices, {sum(counts)//3} triangles")
    print(f"{DEST} ({DEST.stat().st_size:,} bytes)")


if __name__ == "__main__":
    export()
