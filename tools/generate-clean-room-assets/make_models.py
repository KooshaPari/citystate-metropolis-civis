"""Procedural clean-room FBX generator for Civis Metropolis modern props.

Every shape is authored here from primitives (boxes, prisms, cylinders, discs,
cones). No game assets, templates or external files are read. Blender exports
binary FBX with its default axis/unit settings (front -Y, up Z, 1 unit = 1 m).
"""
import bpy
import math
import os
import sys

OUT = sys.argv[sys.argv.index("--") + 1]
os.makedirs(OUT, exist_ok=True)


def clear():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for block in (bpy.data.meshes, bpy.data.materials):
        for item in list(block):
            if item.users == 0:
                block.remove(item)


def material(name, color):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1.0)
    return mat


def finish(name, mat):
    """Tag every mesh with a simple planar UV and one material, export, reset."""
    for obj in bpy.context.scene.objects:
        if obj.type != "MESH":
            continue
        obj.data.materials.clear()
        obj.data.materials.append(mat)
        if not obj.data.uv_layers:
            obj.data.uv_layers.new(name="UVMap")
            uv = obj.data.uv_layers.active.data
            for poly in obj.data.polygons:
                for loop_idx in poly.loop_indices:
                    v = obj.data.vertices[obj.data.loops[loop_idx].vertex_index].co
                    uv[loop_idx].uv = ((v.x + 16.0) / 32.0, (v.y + 16.0) / 32.0)
    bpy.ops.object.select_all(action="DESELECT")
    for obj in bpy.context.scene.objects:
        if obj.type == "MESH":
            obj.select_set(True)
    path = os.path.join(OUT, name + ".fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True)
    print("EXPORTED", path)
    clear()


def box(name, pos, size, mat, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_cube_add(location=pos, rotation=rot)
    obj = bpy.context.object
    obj.name = name
    obj.scale = (size[0] * 0.5, size[1] * 0.5, size[2] * 0.5)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    return obj


def cyl(name, pos, radius, depth, mat, verts=10, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_cylinder_add(vertices=verts, radius=radius, depth=depth, location=pos, rotation=rot)
    obj = bpy.context.object
    obj.name = name
    return obj


def wedge(name, pos, size, mat):
    """Triangular prism: slope rises along +Y."""
    sx, sy, sz = size[0] * 0.5, size[1] * 0.5, size[2]
    x, y, z = pos
    v = [(-sx, -sy, 0), (sx, -sy, 0), (-sx, sy, sz), (sx, sy, sz),
         (-sx, -sy, sz), (sx, -sy, sz)]
    faces = [(0, 1, 5, 4), (0, 4, 2), (1, 3, 5), (2, 4, 5, 3), (0, 2, 3, 1)]
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([(x + a, y + b, z + c) for a, b, c in v], [], faces)
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def tracks(y, length, mat):
    for side in (-1, 1):
        box("track", (side * 1.35, y, 0.42), (0.62, length, 0.84), mat)
        for i in range(5):
            cyl("roadwheel", (side * 1.35, y - length * 0.38 + i * length * 0.19, 0.42),
                0.28, 0.62, mat, 8, rot=(math.pi / 2, 0, 0))


def turret_gun(mat, x, y, z, barrel_len, barrel_radius, turret_size, turret_rot=0):
    box("turret", (x, y, z), turret_size, mat, rot=(0, 0, turret_rot))
    cyl("mantlet", (x, y - turret_size[1] * 0.5, z), barrel_radius * 2.2, 0.3, mat,
        10, rot=(math.pi / 2, 0, 0))
    cyl("barrel", (x, y - turret_size[1] * 0.5 - barrel_len * 0.5, z),
        barrel_radius, barrel_len, mat, 10, rot=(math.pi / 2, 0, 0))


def build_mbt(mat):
    tracks(0.1, 6.0, mat)
    wedge("hull", (0, 0.1, 0.78), (2.5, 5.6, 0.9), mat)
    box("deck", (0, 0.25, 1.68), (2.2, 4.0, 0.26), mat)
    turret_gun(mat, 0, -0.05, 2.2, 3.6, 0.14, (1.9, 2.2, 0.82))
    box("hatch", (0.4, 0.3, 2.72), (0.55, 0.55, 0.14), mat)


def build_ifv(mat):
    tracks(0, 5.4, mat)
    wedge("hull", (0, 0, 0.8), (2.4, 5.1, 0.85), mat)
    box("roof", (0, 0.3, 1.7), (2.05, 3.4, 0.24), mat)
    turret_gun(mat, 0, -0.15, 2.05, 2.5, 0.075, (1.25, 1.45, 0.65))
    box("rear_ramp", (0, 2.55, 1.45), (1.8, 0.18, 0.9), mat)


def build_spg(mat):
    tracks(0.3, 6.2, mat)
    box("hull", (0, 0.4, 1.15), (2.6, 5.9, 1.0), mat)
    box("rear_turret", (0, 1.15, 2.0), (2.3, 2.6, 1.15), mat)
    cyl("barrel", (0, -0.3, 2.45), 0.16, 5.0, mat, 12, rot=(math.pi / 2 - 0.42, 0, 0))
    box("spade", (0, 3.3, 0.45), (2.5, 0.4, 0.9), mat)


def wheels(mat, ys, half_width=1.2, radius=0.62):
    for y in ys:
        for side in (-1, 1):
            cyl("wheel", (side * half_width, y, radius), radius, 0.36, mat, 10, rot=(math.pi / 2, 0, 0))


def build_himars(mat):
    box("chassis", (0, 0, 1.0), (2.5, 7.4, 0.85), mat)
    wheels(mat, [-2.5, -1.3, 1.6, 2.7])
    box("cab", (0, 2.35, 2.0), (2.35, 2.1, 1.8), mat)
    box("windshield", (0, 1.27, 2.15), (2.1, 0.1, 0.8), mat)
    box("pod", (0, -1.1, 2.35), (2.0, 2.9, 1.1), mat, rot=(-0.52, 0, 0))
    for side in (-1, 1):
        for i in range(2):
            cyl("rocket_tube", (side * 0.55, -1.1, 2.95), 0.19, 2.75, mat, 8, rot=(-0.52, 0, 0))


def build_sam(mat):
    box("chassis", (0, 0, 1.05), (2.7, 7.0, 0.9), mat)
    wheels(mat, [-2.4, -1.2, 1.5, 2.6], 1.3, 0.65)
    box("cab", (0, 2.1, 2.05), (2.4, 2.0, 1.7), mat)
    box("erector", (0, -0.8, 2.1), (2.2, 3.6, 0.45), mat, rot=(-0.82, 0, 0))
    for row in range(2):
        for col in range(2):
            cyl("canister", (-0.6 + col * 1.2, -1.0 - row * 0.75, 2.75 + row * 0.42),
                0.26, 2.9, mat, 8, rot=(-0.82, 0, 0))


def build_mrap(mat):
    box("hull", (0, 0, 1.4), (2.6, 6.0, 1.4), mat)
    wheels(mat, [-2.1, 0, 2.1], 1.35, 0.72)
    wedge("nose", (0, -2.9, 1.2), (2.5, 1.0, 0.7), mat)
    box("cab", (0, 0.2, 2.5), (2.4, 2.6, 1.3), mat)
    for side in (-1, 1):
        box("window", (side * 1.22, -0.6, 2.6), (0.08, 0.9, 0.6), mat)
    box("roof_hatch", (0, 0.2, 3.2), (0.7, 0.7, 0.18), mat)


def build_infantry(mat):
    for i, x in enumerate([-0.55, 0, 0.55]):
        z = 0.0
        cyl("legs", (x, 0, 0.42), 0.16, 0.85, mat, 6)
        box("torso", (x, 0, 1.22), (0.46, 0.3, 0.72), mat)
        cyl("head", (x, 0, 1.75), 0.17, 0.34, mat, 8)
        cyl("rifle", (x + 0.28, -0.22, 1.2), 0.045, 0.95, mat, 6, rot=(math.pi / 2, 0, 0))
    box("base", (0, 0, 0.04), (1.9, 0.8, 0.08), mat)


def build_drone(mat):
    box("body", (0, 0, 0.42), (0.55, 0.8, 0.28), mat)
    for sx in (-1, 1):
        for sy in (-1, 1):
            ax, ay = sx * 0.8, sy * 0.8
            box("arm", (ax * 0.5, ay * 0.5, 0.42), (0.1, 0.1, 0.08), mat,
                rot=(0, 0, math.atan2(ay, ax)))
            cyl("motor", (ax, ay, 0.45), 0.11, 0.18, mat, 8)
            cyl("rotor", (ax, ay, 0.56), 0.42, 0.025, mat, 12)
    box("camera", (0, -0.42, 0.3), (0.16, 0.16, 0.16), mat)


def build_helo(mat):
    cyl("fuselage", (0, 0, 1.9), 0.85, 5.2, mat, 12, rot=(math.pi / 2, 0, 0))
    box("nose", (0, -2.6, 1.8), (1.2, 1.1, 1.2), mat)
    box("tail_boom", (0, 3.2, 2.1), (0.42, 3.2, 0.42), mat)
    box("tail_fin", (0, 4.7, 2.6), (0.12, 0.8, 1.2), mat)
    cyl("rotor_mast", (0, 0, 2.9), 0.12, 0.6, mat, 8)
    cyl("main_rotor", (0, 0, 3.2), 4.2, 0.05, mat, 16)
    cyl("tail_rotor", (0.3, 4.7, 2.5), 0.9, 0.05, mat, 12, rot=(0, math.pi / 2, 0))
    for side in (-1, 1):
        box("stub_wing", (side * 1.4, -0.2, 1.8), (1.4, 1.0, 0.14), mat)
        cyl("rocket_pod", (side * 1.7, -0.2, 1.55), 0.2, 0.9, mat, 8, rot=(math.pi / 2, 0, 0))
    for side in (-1, 1):
        box("skid", (side * 0.9, 0, 0.35), (0.12, 4.2, 0.12), mat)


def build_jet(mat):
    cyl("fuselage", (0, 0, 1.9), 0.62, 6.4, mat, 12, rot=(math.pi / 2, 0, 0))
    box("nose", (0, -3.3, 1.9), (0.8, 1.3, 0.7), mat)
    for side in (-1, 1):
        v = [(0, -1.3, 0), (side * 3.3, 1.2, 0), (side * 3.3, 2.2, 0), (0, 1.6, 0)]
        mesh = bpy.data.meshes.new("wing")
        mesh.from_pydata([(a, b, c + 1.9) for a, b, c in v], [], [(0, 1, 2, 3)])
        mesh.update()
        obj = bpy.data.objects.new("wing", mesh)
        bpy.context.collection.objects.link(obj)
        box("tail", (side * 0.5, 2.9, 2.4), (0.12, 1.3, 1.0), mat, rot=(0, side * 0.18, 0))
    box("intake", (0, -1.0, 1.35), (1.5, 1.2, 0.3), mat)


def build_boat(mat):
    wedge("hull", (0, 0, 0), (3.2, 9.0, 1.5), mat)
    box("deck", (0, 0.5, 1.55), (2.8, 8.0, 0.16), mat)
    box("bridge", (0, 0.4, 2.3), (2.0, 2.2, 1.3), mat)
    box("mast", (0, 0.3, 3.5), (0.12, 0.12, 0.9), mat)
    cyl("deck_gun", (0, -2.4, 2.05), 0.16, 1.3, mat, 8, rot=(math.pi / 2, 0, 0))


def build_guard_tower(mat):
    for x in (-1.4, 1.4):
        for y in (-1.4, 1.4):
            box("leg", (x, y, 2.5), (0.22, 0.22, 5.0), mat)
    for z in (1.5, 3.2, 4.8):
        for y in (-1.4, 1.4):
            box("brace", (0, y, z), (3.0, 0.12, 0.12), mat)
            box("brace", (0, y, z), (0.12, 0.12, 3.0), mat)
    box("platform", (0, 0, 5.1), (3.6, 3.6, 0.22), mat)
    box("cabin", (0, 0, 5.9), (3.0, 3.0, 1.4), mat)
    box("roof", (0, 0, 6.75), (3.7, 3.7, 0.18), mat)
    for side in (-1, 1):
        box("spotlight", (side * 1.2, -1.6, 6.1), (0.35, 0.2, 0.35), mat)
    box("ladder", (0, 1.85, 2.7), (0.7, 0.1, 5.0), mat)


def build_wall(mat):
    box("base", (0, 0, 0.25), (6.0, 1.4, 0.5), mat)
    for i in range(4):
        box("barrier", (0, -2.0 + i * 1.35, 1.05), (5.6, 0.95, 1.1), mat,
            rot=(0.10 * (-1 if i % 2 else 1), 0, 0))
    for side in (-1, 1):
        box("endpost", (side * 2.9, 0, 0.9), (0.3, 1.5, 1.8), mat)


def build_checkpoint(mat):
    box("road", (0, 0, 0.08), (8.0, 7.0, 0.16), mat)
    box("booth", (-3.0, 0, 1.5), (2.0, 2.0, 2.7), mat)
    box("canopy", (0, 0, 3.3), (7.5, 2.6, 0.22), mat)
    for x in (-3.5, 3.5):
        box("column", (x, 0, 1.7), (0.25, 0.25, 3.2), mat)
    box("barrier", (2.2, 0, 1.05), (0.22, 5.8, 0.22), mat, rot=(0, 0.25, 0))
    box("barrier_base", (2.2, -2.8, 0.55), (0.7, 0.7, 1.1), mat)
    box("sign", (-2.9, -1.1, 2.8), (1.6, 0.1, 0.5), mat)


def build_radar(mat):
    for x in (-1.3, 1.3):
        for y in (-1.3, 1.3):
            box("lattice_leg", (x, y, 3.0), (0.18, 0.18, 6.0), mat)
    for z in (1.5, 3.0, 4.5):
        box("cross", (0, 0, z), (2.8, 0.1, 0.1), mat)
        box("cross", (0, 0, z), (0.1, 2.8, 0.1), mat)
    box("platform", (0, 0, 6.1), (2.6, 2.6, 0.2), mat)
    cyl("mast", (0, 0, 6.8), 0.12, 1.3, mat, 8)
    bpy.ops.mesh.primitive_uv_sphere_add(segments=20, ring_count=10, radius=1.6,
                                         location=(0, 0, 8.1), rotation=(0.6, 0, 0))
    bpy.context.object.name = "dish"
    # Scale the sphere flat to read as a parabolic dish.
    bpy.context.object.scale = (1.0, 1.0, 0.12)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    cyl("feed", (0, 0, 8.8), 0.08, 1.0, mat, 8)


def build_bunker(mat):
    box("foundation", (0, 0, 0.35), (6.5, 6.0, 0.7), mat)
    box("walls", (0, 0, 1.6), (5.8, 5.3, 2.0), mat)
    box("roof", (0, 0, 2.85), (6.4, 5.9, 0.6), mat)
    box("roof_cover", (0, 0, 3.2), (5.4, 4.9, 0.2), mat)
    box("entrance", (0, -2.9, 1.2), (1.5, 0.25, 1.9), mat)
    for side in (-1, 1):
        box(" embrasure", (side * 1.8, -2.7, 1.9), (1.0, 0.3, 0.35), mat)
    for x in (-2.4, 2.4):
        for y in (-2.1, 2.1):
            box("buttress", (x, y, 1.5), (0.5, 0.5, 2.4), mat)


def build_dragons_teeth(mat):
    box("base", (0, 0, 0.12), (7.2, 2.2, 0.24), mat)
    for i in range(4):
        x = -2.7 + i * 1.8
        # Four-sided pyramid built as a cone with four vertices.
        bpy.ops.mesh.primitive_cone_add(vertices=4, radius1=0.72, radius2=0.0,
                                        depth=1.25, location=(x, 0, 0.75))
        obj = bpy.context.object
        obj.name = "tooth"
        obj.rotation_euler.z = math.pi / 4


BUILDERS = {
    "civis_mbt": build_mbt,
    "civis_ifv": build_ifv,
    "civis_spg": build_spg,
    "civis_himars": build_himars,
    "civis_sam": build_sam,
    "civis_mrap": build_mrap,
    "civis_infantry": build_infantry,
    "civis_fpv_drone": build_drone,
    "civis_helo": build_helo,
    "civis_jet": build_jet,
    "civis_patrol_boat": build_boat,
    "civis_guard_tower": build_guard_tower,
    "civis_perimeter_wall": build_wall,
    "civis_border_checkpoint": build_checkpoint,
    "civis_radar_dish": build_radar,
    "civis_bunker": build_bunker,
    "civis_dragons_teeth": build_dragons_teeth,
}

for name, builder in BUILDERS.items():
    clear()
    mat = material(name + "_mat", (0.43, 0.46, 0.38))
    builder(mat)
    finish(name, mat)

print("DONE", len(BUILDERS), "models in", OUT)
