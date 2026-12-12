"""Procedural lunar rock generator.

Builds a high-poly rock from a fractured, weathered sphere, decimates it to a
game mesh with two lower LODs, bakes normal, albedo and ambient occlusion maps
from the high-poly onto the game mesh, and exports an FBX (Y up, LOD0-LOD2 as
separate meshes) for Unity. Optionally renders a preview under low-angle sunlight.

Run headless:
    blender -b --factory-startup --python Tools/Blender/lunar_rock.py -- \
        --seed 3 --out SourceData/Rocks [--tris 3000] [--tex 1024] [--erosion 0.0] [--preview]

--erosion 0 gives a fresh, angular block (young crater ejecta); 1 gives a block
rounded by billions of years of micrometeorite bombardment.

The same seed always gives the same rock.
"""

import argparse
import json
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Vector, noise


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--out", required=True)
    p.add_argument("--tris", type=int, default=3000, help="target triangles of the game mesh")
    p.add_argument("--tex", type=int, default=1024, help="baked texture size")
    p.add_argument("--size", type=float, default=1.0, help="rock radius in metres")
    p.add_argument("--erosion", type=float, default=0.0, help="0 fresh and angular, 1 old and rounded")
    p.add_argument("--glb", action="store_true", help="also export a GLB")
    p.add_argument("--preview", action="store_true")
    return p.parse_args(argv)


def fbm(p, octaves, lacunarity=2.0, gain=0.5):
    total, amp, freq = 0.0, 1.0, 1.0
    for _ in range(octaves):
        total += amp * noise.noise(p * freq)
        amp *= gain
        freq *= lacunarity
    return total


def smin(a, b, k):
    """Smooth minimum: rounds the edge where two surfaces meet (weathering)."""
    h = max(k - abs(a - b), 0.0) / k
    return min(a, b) - h * h * k * 0.25


def random_unit(rng):
    z = rng.uniform(-1.0, 1.0)
    t = rng.uniform(0.0, 2.0 * math.pi)
    s = math.sqrt(1.0 - z * z)
    return Vector((s * math.cos(t), s * math.sin(t), z))


def build_high_poly(seed, size, erosion=0.0):
    rng = random.Random(seed)
    offset = Vector((rng.uniform(-500, 500), rng.uniform(-500, 500), rng.uniform(-500, 500)))

    # Fracture planes give the angular faces of an impact-broken block.
    planes = [(random_unit(rng), rng.uniform(0.42, 0.72)) for _ in range(rng.randint(8, 13))]
    # Erosion rounds the fracture edges and wears down cracks and grain.
    edge_round = 0.025 + 0.16 * erosion
    crack_depth = 0.022 * (1.0 - 0.8 * erosion)
    grain = 1.0 - 0.6 * erosion
    # Small pits from micrometeorite impacts.
    pits = [(random_unit(rng), rng.uniform(0.06, 0.16), rng.uniform(0.015, 0.04))
            for _ in range(rng.randint(3, 7))]
    squash = Vector((1.0, rng.uniform(0.7, 0.95), rng.uniform(0.5, 0.7)))
    crack_scale = rng.uniform(2.2, 3.5)

    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=8, radius=1.0)
    obj = bpy.context.active_object
    obj.name = f"Rock_{seed:03d}_high"

    bm = bmesh.new()
    bm.from_mesh(obj.data)
    for v in bm.verts:
        d = v.co.normalized()
        r = 0.95 + 0.3 * fbm(d * 1.3 + offset, 3)
        for n, c in planes:
            dp = d.dot(n)
            if dp > 0.05:
                r = smin(r, c / dp, edge_round)
        for centre, radius, depth in pits:
            dist = (d - centre).length
            if dist < radius:
                t = dist / radius
                r -= depth * (1.0 - t * t) ** 2
        # Thermal-fatigue cracks along voronoi cell borders.
        dists, _ = noise.voronoi(d * crack_scale + offset)
        edge = dists[1] - dists[0]
        # A noise mask keeps only some crack segments, so they do not form a regular web.
        crack_mask = max(0.0, noise.noise(d * 1.7 + offset * 0.37) * 2.0 - 0.2)
        if edge < 0.08 and crack_mask > 0.0:
            r -= crack_depth * min(crack_mask, 1.0) * (1.0 - edge / 0.08) ** 2
        # Grain: ridged noise gives sharp-edged chips instead of soft bumps.
        r += 0.016 * fbm(d * 7.0 + offset, 4)
        r -= 0.010 * grain * abs(noise.noise(d * 22.0 + offset))
        r -= 0.004 * grain * abs(noise.noise(d * 60.0 + offset))
        p = d * r
        v.co = Vector((p.x * squash.x, p.y * squash.y, p.z * squash.z)) * size
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.shade_smooth()
    return obj


def regolith_material(name, seed):
    """Procedural grey-brown albedo (lunar highland/mare range 0.07-0.2)."""
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    bsdf.inputs["Roughness"].default_value = 0.95

    coord = nt.nodes.new("ShaderNodeTexCoord")
    mapping = nt.nodes.new("ShaderNodeMapping")
    mapping.inputs["Location"].default_value = (seed * 7.3, seed * 3.1, seed * 1.7)
    nt.links.new(coord.outputs["Object"], mapping.inputs["Vector"])

    big = nt.nodes.new("ShaderNodeTexNoise")
    big.inputs["Scale"].default_value = 2.5
    big.inputs["Detail"].default_value = 6.0
    nt.links.new(mapping.outputs["Vector"], big.inputs["Vector"])

    speck = nt.nodes.new("ShaderNodeTexVoronoi")
    speck.inputs["Scale"].default_value = 60.0
    nt.links.new(mapping.outputs["Vector"], speck.inputs["Vector"])

    ramp = nt.nodes.new("ShaderNodeValToRGB")
    ramp.color_ramp.elements[0].position = 0.35
    ramp.color_ramp.elements[0].color = (0.075, 0.072, 0.068, 1.0)
    ramp.color_ramp.elements[1].position = 0.7
    ramp.color_ramp.elements[1].color = (0.19, 0.18, 0.165, 1.0)
    nt.links.new(big.outputs["Fac"], ramp.inputs["Fac"])

    # Bright mineral specks.
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = "RGBA"
    mix.inputs["B"].default_value = (0.32, 0.31, 0.29, 1.0)
    sp_ramp = nt.nodes.new("ShaderNodeMapRange")
    sp_ramp.inputs["From Min"].default_value = 0.0
    sp_ramp.inputs["From Max"].default_value = 0.08
    sp_ramp.inputs["To Min"].default_value = 0.6
    sp_ramp.inputs["To Max"].default_value = 0.0
    nt.links.new(speck.outputs["Distance"], sp_ramp.inputs["Value"])
    nt.links.new(sp_ramp.outputs["Result"], mix.inputs["Factor"])
    nt.links.new(ramp.outputs["Color"], mix.inputs["A"])
    nt.links.new(mix.outputs["Result"], bsdf.inputs["Base Color"])
    return mat


def add_dust(mat, zmin, zmax):
    """Coat up-facing surfaces and the lower part with lighter, finer regolith."""
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    base = bsdf.inputs["Base Color"].links[0].from_socket

    geo = nt.nodes.new("ShaderNodeNewGeometry")
    to_obj = nt.nodes.new("ShaderNodeVectorTransform")
    to_obj.vector_type = "NORMAL"
    to_obj.convert_from = "WORLD"
    to_obj.convert_to = "OBJECT"
    nt.links.new(geo.outputs["Normal"], to_obj.inputs["Vector"])
    sep_n = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(to_obj.outputs["Vector"], sep_n.inputs["Vector"])
    up = nt.nodes.new("ShaderNodeMapRange")
    up.inputs["From Min"].default_value = 0.55
    up.inputs["From Max"].default_value = 0.9
    nt.links.new(sep_n.outputs["Z"], up.inputs["Value"])

    coord = nt.nodes.new("ShaderNodeTexCoord")
    sep_p = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(coord.outputs["Object"], sep_p.inputs["Vector"])
    low = nt.nodes.new("ShaderNodeMapRange")
    low.inputs["From Min"].default_value = zmin + 0.22 * (zmax - zmin)
    low.inputs["From Max"].default_value = zmin
    nt.links.new(sep_p.outputs["Z"], low.inputs["Value"])

    breakup = nt.nodes.new("ShaderNodeTexNoise")
    breakup.inputs["Scale"].default_value = 9.0
    breakup.inputs["Detail"].default_value = 8.0
    nt.links.new(coord.outputs["Object"], breakup.inputs["Vector"])

    amount = nt.nodes.new("ShaderNodeMath")
    amount.operation = "MAXIMUM"
    nt.links.new(up.outputs["Result"], amount.inputs[0])
    nt.links.new(low.outputs["Result"], amount.inputs[1])
    masked = nt.nodes.new("ShaderNodeMath")
    masked.operation = "MULTIPLY"
    nt.links.new(amount.outputs["Value"], masked.inputs[0])
    nt.links.new(breakup.outputs["Fac"], masked.inputs[1])
    sharpen = nt.nodes.new("ShaderNodeMapRange")
    sharpen.inputs["From Min"].default_value = 0.3
    sharpen.inputs["From Max"].default_value = 0.6
    nt.links.new(masked.outputs["Value"], sharpen.inputs["Value"])

    dust = nt.nodes.new("ShaderNodeMix")
    dust.data_type = "RGBA"
    dust.inputs["B"].default_value = (0.21, 0.2, 0.19, 1.0)
    nt.links.new(sharpen.outputs["Result"], dust.inputs["Factor"])
    nt.links.new(base, dust.inputs["A"])
    nt.links.new(dust.outputs["Result"], bsdf.inputs["Base Color"])


def make_low_poly(high, tris):
    low = high.copy()
    low.data = high.data.copy()
    low.name = high.name.replace("_high", "")
    bpy.context.collection.objects.link(low)
    faces = len(low.data.polygons)
    mod = low.modifiers.new("Decimate", "DECIMATE")
    mod.ratio = min(1.0, tris / faces)
    bpy.context.view_layer.objects.active = low
    bpy.ops.object.select_all(action="DESELECT")
    low.select_set(True)
    bpy.ops.object.modifier_apply(modifier=mod.name)

    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.004)
    bpy.ops.object.mode_set(mode="OBJECT")
    low.data.materials.clear()
    return low


def bake_maps(high, low, tex, out_dir):
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 32
    scene.render.bake.margin = 8

    mat = bpy.data.materials.new(low.name + "_mat")
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    bsdf.inputs["Roughness"].default_value = 0.95
    low.data.materials.append(mat)

    images = {}
    for kind, colorspace in (("albedo", "sRGB"), ("normal", "Non-Color"), ("ao", "Non-Color")):
        img = bpy.data.images.new(f"{low.name}_{kind}", tex, tex, alpha=False)
        img.colorspace_settings.name = colorspace
        node = nt.nodes.new("ShaderNodeTexImage")
        node.image = img
        images[kind] = (img, node)

    bpy.ops.object.select_all(action="DESELECT")
    high.select_set(True)
    low.select_set(True)
    bpy.context.view_layer.objects.active = low

    for kind, bake_type, extra in (("normal", "NORMAL", {}),
                                   ("albedo", "DIFFUSE", {"pass_filter": {"COLOR"}}),
                                   ("ao", "AO", {})):
        img, node = images[kind]
        nt.nodes.active = node
        bpy.ops.object.bake(type=bake_type, use_selected_to_active=True,
                            cage_extrusion=0.04 * max(low.dimensions), margin=8, **extra)
        img.filepath_raw = os.path.join(out_dir, f"{low.name}_{kind}.png")
        img.file_format = "PNG"
        img.save()

    albedo_node = images["albedo"][1]
    normal_node = images["normal"][1]
    nmap = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(albedo_node.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(normal_node.outputs["Color"], nmap.inputs["Color"])
    nt.links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])


def export_glb(low, out_dir):
    bpy.ops.object.select_all(action="DESELECT")
    low.select_set(True)
    bpy.context.view_layer.objects.active = low
    path = os.path.join(out_dir, f"{low.name}.glb")
    bpy.ops.export_scene.gltf(filepath=path, use_selection=True, export_format="GLB",
                              export_apply=True)
    return path


def make_lods(low, ratios=(0.25, 0.07)):
    """Lower LODs by decimating the game mesh; they keep its UVs and material."""
    lods = [low]
    for i, ratio in enumerate(ratios, start=1):
        lod = low.copy()
        lod.data = low.data.copy()
        lod.name = f"{low.name}_LOD{i}"
        bpy.context.collection.objects.link(lod)
        mod = lod.modifiers.new("Decimate", "DECIMATE")
        mod.ratio = ratio
        bpy.ops.object.select_all(action="DESELECT")
        lod.select_set(True)
        bpy.context.view_layer.objects.active = lod
        bpy.ops.object.modifier_apply(modifier=mod.name)
        lods.append(lod)
    return lods


def export_fbx(lods, out_dir, name):
    """Unity-ready FBX: metres, Y up, axis conversion baked into the vertices."""
    bpy.ops.object.select_all(action="DESELECT")
    for i, lod in enumerate(lods):
        lod.data.name = f"{name}_LOD{i}"
        lod.select_set(True)
    path = os.path.join(out_dir, f"{name}.fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={"MESH"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z",
                             axis_up="Y", bake_space_transform=True,
                             mesh_smooth_type="OFF", use_tspace=False,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False)
    return path


def build_ground(low, seed, size=24.0, res=320):
    """Regolith ground: gentle undulation, small craters, and a soft mound of
    regolith banked against the rock, which sits about 15% buried."""
    rng = random.Random(seed + 500)
    offset = Vector((rng.uniform(-500, 500), rng.uniform(-500, 500), 0))
    zmin = min((low.matrix_world @ v.co).z for v in low.data.vertices)
    base = zmin + 0.15 * low.dimensions.z
    half = (low.dimensions.x * 0.5, low.dimensions.y * 0.5)
    craters = [(Vector((rng.uniform(-8, 8), rng.uniform(-8, 8), 0)), rng.uniform(0.3, 1.6))
               for _ in range(14)]
    craters = [(c, r) for c, r in craters if c.length > max(half) * 1.6 + r]

    bm = bmesh.new()
    bmesh.ops.create_grid(bm, x_segments=res, y_segments=res, size=size * 0.5)
    for v in bm.verts:
        x, y = v.co.x, v.co.y
        h = 0.06 * fbm(Vector((x * 0.15, y * 0.15, 0)) + offset, 4)
        h += 0.012 * fbm(Vector((x * 1.5, y * 1.5, 0)) + offset, 3)
        for c, r in craters:
            t = Vector((x, y, 0)).__sub__(c).length / r
            if t < 1.0:
                h -= 0.14 * r * (1.0 - t * t) ** 1.5
            elif t < 1.8:
                h += 0.035 * r * math.exp(-((t - 1.0) / 0.3) ** 2)
        # Mound banked against the rock footprint (elliptical distance).
        e = math.sqrt((x / max(half[0], 1e-3)) ** 2 + (y / max(half[1], 1e-3)) ** 2)
        h += 0.06 * low.dimensions.z * math.exp(-((max(e - 0.85, 0.0)) / 0.35) ** 2)
        v.co.z = base + h
    mesh = bpy.data.meshes.new("Ground")
    bm.to_mesh(mesh)
    bm.free()
    mesh.shade_smooth()
    ground = bpy.data.objects.new("Ground", mesh)
    bpy.context.collection.objects.link(ground)
    return ground


def scatter_debris(low, ground, seed, count=60):
    """Small fragments around the rock, denser nearby, partly buried."""
    rng = random.Random(seed + 900)
    depsgraph = bpy.context.evaluated_depsgraph_get()
    span = max(low.dimensions)
    for i in range(count):
        dist = span * (0.6 + rng.expovariate(1.0) * 0.9)
        ang = rng.uniform(0, 2 * math.pi)
        x, y = dist * math.cos(ang), dist * math.sin(ang)
        hit, loc, *_ = ground.ray_cast(Vector((x, y, 50)), Vector((0, 0, -1)), depsgraph=depsgraph)
        if not hit:
            continue
        frag = low.copy()
        frag.name = f"Debris_{i:02d}"
        scale = span * rng.uniform(0.015, 0.09) / span
        frag.scale = (scale, scale * rng.uniform(0.7, 1.0), scale * rng.uniform(0.5, 0.9))
        frag.rotation_euler = (rng.uniform(0, 6.3), rng.uniform(0, 6.3), rng.uniform(0, 6.3))
        frag.location = (loc.x, loc.y, loc.z - 0.2 * frag.scale[2] * low.dimensions.z)
        bpy.context.collection.objects.link(frag)


def render_preview(low, high, out_dir, seed):
    scene = bpy.context.scene
    high.hide_render = True
    high.hide_set(True)

    ground = build_ground(low, seed)
    gmat = regolith_material("Ground", seed + 1000)
    gramp = next(n for n in gmat.node_tree.nodes if n.type == "VALTORGB")
    gramp.color_ramp.elements[0].color = (0.11, 0.105, 0.1, 1.0)
    gramp.color_ramp.elements[1].color = (0.14, 0.135, 0.128, 1.0)
    bump = gmat.node_tree.nodes.new("ShaderNodeBump")
    gnoise = gmat.node_tree.nodes.new("ShaderNodeTexNoise")
    gnoise.inputs["Scale"].default_value = 12.0
    gnoise.inputs["Detail"].default_value = 8.0
    bump.inputs["Strength"].default_value = 0.6
    gmat.node_tree.links.new(gnoise.outputs["Fac"], bump.inputs["Height"])
    gmat.node_tree.links.new(bump.outputs["Normal"],
                             gmat.node_tree.nodes["Principled BSDF"].inputs["Normal"])
    ground.data.materials.append(gmat)
    scatter_debris(low, ground, seed)

    # Low sun as at lunar morning; no atmosphere, black sky, faint earthshine fill.
    bpy.ops.object.light_add(type="SUN")
    sun = bpy.context.active_object
    elevation, azimuth = math.radians(14), math.radians(25)
    to_sun = Vector((math.cos(elevation) * math.cos(azimuth),
                     math.cos(elevation) * math.sin(azimuth), math.sin(elevation)))
    sun.rotation_euler = (-to_sun).to_track_quat("-Z", "Y").to_euler()
    sun.data.energy = 3.0
    sun.data.angle = math.radians(0.53)
    world = bpy.data.worlds.new("Space")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.004, 0.005, 0.007, 1)
    scene.world = world

    span = max(low.dimensions)
    bpy.ops.object.camera_add(location=(span * 2.2, -span * 2.6, span * 0.9))
    cam = bpy.context.active_object
    cam.data.lens = 50
    track = cam.constraints.new("TRACK_TO")
    track.target = low
    scene.camera = cam

    scene.render.engine = "CYCLES"
    scene.cycles.samples = 128
    scene.cycles.use_denoising = True
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 800
    scene.view_settings.view_transform = "AgX"
    scene.render.filepath = os.path.join(out_dir, f"{low.name}_preview.png")
    bpy.ops.render.render(write_still=True)
    return scene.render.filepath


def main():
    args = parse_args()
    out_dir = os.path.abspath(args.out)
    os.makedirs(out_dir, exist_ok=True)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    high = build_high_poly(args.seed, args.size, args.erosion)
    mat = regolith_material(high.name + "_mat", args.seed)
    zs = [v.co.z for v in high.data.vertices]
    add_dust(mat, min(zs), max(zs))
    high.data.materials.append(mat)
    low = make_low_poly(high, args.tris)
    bake_maps(high, low, args.tex, out_dir)
    name = low.name
    lods = make_lods(low)
    fbx = export_fbx(lods, out_dir, name)
    # Sidecar read by the Unity rock library builder.
    with open(os.path.join(out_dir, f"{name}.json"), "w", encoding="utf-8") as f:
        json.dump({"seed": args.seed, "erosion": args.erosion}, f)
    if args.glb:
        export_glb(low, out_dir)
    tris = [sum(len(p.vertices) - 2 for p in lod.data.polygons) for lod in lods]
    print(f"ROCK seed={args.seed} erosion={args.erosion} high_faces={len(high.data.polygons)} "
          f"lod_tris={tris} fbx={fbx}")
    for lod in lods[1:]:
        lod.hide_render = True
    if args.preview:
        print("PREVIEW", render_preview(low, high, out_dir, args.seed))


if __name__ == "__main__":
    main()
