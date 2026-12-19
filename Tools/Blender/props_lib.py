"""Shared helpers for the procedural prop generator (props.py).

Geometry is written in Unity coordinates (x right, y up, z forward, metres) and converted
to Blender's (x right, y forward, z up) here; the FBX export maps it back, so a point given
as (x, y, z) in a script lands at (x, y, z) in the Unity mesh.

Each asset is a set of mid-poly pieces (bevelled hard surface, hardened normals), each with
a procedural Cycles material. They are joined into one mesh with one UV layout, and the
materials are baked into one texture set: albedo, tangent-space normal (OpenGL, as Unity
reads it) and a mask (R metallic, G ambient occlusion, A smoothness).
"""

import math
import os

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector


# ---------------------------------------------------------------- coordinates

def U(x, y=None, z=None):
    """Unity point or direction to Blender."""
    if y is None:
        x, y, z = x
    return Vector((x, z, y))


def US(x, y=None, z=None):
    """Unity size to Blender size."""
    if y is None:
        x, y, z = x
    return Vector((x, z, y))


# ---------------------------------------------------------------- scene

def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    Mat.registry.clear()
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.use_denoising = False
    return scene


def link(obj):
    bpy.context.scene.collection.objects.link(obj)
    return obj


def _mat(mat):
    return mat.mat if isinstance(mat, Mat) else mat


def mesh_object(name, bm, mat, matrix=None, smooth_faces=True):
    """Make an object from a bmesh; the geometry is moved before any modifier, so custom
    normals made by a bevel are never transformed afterwards."""
    if matrix is not None:
        bm.transform(matrix)
    for f in bm.faces:
        f.smooth = smooth_faces
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    obj = link(bpy.data.objects.new(name, me))
    if mat is not None:
        me.materials.append(_mat(mat))
    return obj


def apply_modifiers(obj):
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    me = bpy.data.meshes.new_from_object(ev, preserve_all_data_layers=True, depsgraph=dg)
    old = obj.data
    obj.modifiers.clear()
    obj.data = me
    if old.users == 0:
        bpy.data.meshes.remove(old)
    return obj


def bevel(obj, width, segments=2, angle=35.0):
    """Round hard edges; hardened normals keep the flats flat in the game mesh."""
    if width <= 0:
        return obj
    m = obj.modifiers.new("Bevel", "BEVEL")
    m.width = width
    m.segments = segments
    m.limit_method = "ANGLE"
    m.angle_limit = math.radians(angle)
    m.harden_normals = True
    m.miter_outer = "MITER_ARC"
    m.use_clamp_overlap = True
    apply_modifiers(obj)
    return obj


def sharpen(obj, angle=40.0):
    """For pieces without a bevel: smooth shading, hard edges above the angle."""
    obj.data.shade_smooth()
    obj.data.set_sharp_from_angle(angle=math.radians(angle))
    return obj


def unity_rotation(euler_deg):
    """Unity applies Euler angles as z, then x, then y, in a left-handed frame. In Blender
    axes Unity x is x, Unity y is z and Unity z is y; that swap flips handedness, so every
    angle changes sign."""
    ex, ey, ez = (math.radians(a) for a in euler_deg)
    rx = Matrix.Rotation(-ex, 3, "X")
    ry = Matrix.Rotation(-ey, 3, "Z")
    rz = Matrix.Rotation(-ez, 3, "Y")
    return ry @ rx @ rz


def axis_matrix(axis):
    """Rotation taking Blender +Z (a primitive's axis) onto a Unity axis name or vector."""
    if isinstance(axis, str):
        axis = {"x": (1, 0, 0), "y": (0, 1, 0), "z": (0, 0, 1),
                "-x": (-1, 0, 0), "-y": (0, -1, 0), "-z": (0, 0, -1)}[axis]
    d = U(axis).normalized()
    return Vector((0, 0, 1)).rotation_difference(d).to_matrix()


def place(centre=(0, 0, 0), rot=None, pre=None):
    """Blender matrix: optional pre (Blender 3x3), then a Unity Euler or a Blender 3x3, then the move."""
    m = Matrix.Identity(3)
    if pre is not None:
        m = pre @ m
    if rot is not None:
        m = (rot if isinstance(rot, Matrix) else unity_rotation(rot)) @ m
    return Matrix.Translation(U(centre)) @ m.to_4x4()


# ---------------------------------------------------------------- primitives (Unity units)

def box(name, centre, size, mat, bev=0.004, segs=2, rot=None):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    s = US(size)
    for v in bm.verts:
        v.co = Vector((v.co.x * s.x, v.co.y * s.y, v.co.z * s.z))
    obj = mesh_object(name, bm, mat, place(centre, rot))
    return bevel(obj, min(bev, 0.45 * min(size)), segs)


def cylinder(name, centre, axis, radius, length, mat, verts=24, bev=0.003, segs=2, rot=None):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=verts,
                          radius1=radius, radius2=radius, depth=length)
    obj = mesh_object(name, bm, mat, place(centre, rot, axis_matrix(axis)))
    if bev > 0:
        return bevel(obj, min(bev, 0.3 * radius, 0.3 * length), segs)
    return sharpen(obj, 50)


def cone(name, centre, axis, r1, r2, length, mat, verts=24, bev=0.0):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=verts,
                          radius1=r1, radius2=r2, depth=length)
    obj = mesh_object(name, bm, mat, place(centre, None, axis_matrix(axis)))
    if bev > 0:
        return bevel(obj, bev, 2)
    return sharpen(obj, 50)


def lathe(name, profile, mat, axis="x", centre=(0, 0, 0), segs=48, sharp=50.0):
    """Revolve a closed profile of (along, radius) points around a Unity axis."""
    bm = bmesh.new()
    rings = []
    for i in range(segs):
        a = 2 * math.pi * i / segs
        c, s = math.cos(a), math.sin(a)
        rings.append([bm.verts.new((r * c, r * s, h)) for h, r in profile])
    n = len(profile)
    for i in range(segs):
        r0, r1 = rings[i], rings[(i + 1) % segs]
        for j in range(n):
            k = (j + 1) % n
            bm.faces.new((r0[j], r1[j], r1[k], r0[k]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    obj = mesh_object(name, bm, mat, place(centre, None, axis_matrix(axis)))
    return sharpen(obj, sharp)


def tube(name, centre, axis, r_out, r_in, length, mat, verts=32, bev=0.0):
    """A hollow cylinder (ring) along the axis."""
    h = 0.5 * length
    obj = lathe(name, [(-h, r_in), (-h, r_out), (h, r_out), (h, r_in)], mat, axis, centre, verts)
    if bev > 0:
        obj.data.shade_smooth()
        bevel(obj, min(bev, 0.3 * (r_out - r_in)), 2)
    return obj


def sphere(name, centre, radius, mat, scale=(1, 1, 1), segs=24, rings=14):
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=segs, v_segments=rings, radius=radius)
    s = US(scale)
    for v in bm.verts:
        v.co = Vector((v.co.x * s.x, v.co.y * s.y, v.co.z * s.z))
    return mesh_object(name, bm, mat, place(centre))


def rod(name, a, b, radius, mat, verts=12, bev=None):
    """A cylinder from Unity point a to Unity point b."""
    a, b = Vector(a), Vector(b)
    d = b - a
    return cylinder(name, tuple((a + b) / 2), tuple(d), radius, d.length, mat, verts=verts,
                    bev=0.25 * radius if bev is None else bev)


def _curve_mesh(name, cu, mat):
    cobj = link(bpy.data.objects.new(name + "_curve", cu))
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(cobj.evaluated_get(dg), depsgraph=dg)
    bpy.data.objects.remove(cobj)
    obj = link(bpy.data.objects.new(name, me))
    me.materials.clear()
    if mat is not None:
        me.materials.append(_mat(mat))
    return obj


def curve_tube(name, points, radius, mat, cyclic=False, verts=12, resolution=8, poly=False):
    """A tube swept through Unity points: smooth (hoses, cables) or straight with bends (frames)."""
    cu = bpy.data.curves.new(name, "CURVE")
    cu.dimensions = "3D"
    cu.bevel_depth = radius
    cu.bevel_resolution = max(1, verts // 4 - 1)
    cu.use_fill_caps = True
    cu.resolution_u = resolution
    if poly:
        sp = cu.splines.new("POLY")
        sp.points.add(len(points) - 1)
        for pt, p in zip(sp.points, points):
            v = U(p)
            pt.co = (v.x, v.y, v.z, 1)
    else:
        sp = cu.splines.new("BEZIER")
        sp.bezier_points.add(len(points) - 1)
        for bp, p in zip(sp.bezier_points, points):
            bp.co = U(p)
            bp.handle_left_type = bp.handle_right_type = "AUTO"
    sp.use_cyclic_u = cyclic
    return sharpen(_curve_mesh(name, cu, mat), 70 if not poly else 40)


def text_mesh(name, text, centre, height, depth, mat, normal="z", up="y", align="CENTER", font=None):
    """Raised letters facing the Unity direction normal, with the given up direction."""
    cu = bpy.data.curves.new(name, "FONT")
    cu.body = text
    cu.size = height
    cu.extrude = 0.5 * depth
    cu.align_x = align
    cu.align_y = "CENTER"
    if font:
        cu.font = bpy.data.fonts.load(font)
    obj = _curve_mesh(name, cu, mat)
    # Text is written along Blender +X, up +Y, facing +Z. Build the basis in Unity terms.
    n = U(_dir(normal)).normalized()
    u = U(_dir(up)).normalized()
    r = u.cross(n).normalized() * -1.0
    # Reading direction r must satisfy r x u = n in Blender's right-handed frame.
    if r.cross(u).dot(n) < 0:
        r = -r
    basis = Matrix((r, u, n)).transposed()
    obj.data.transform(Matrix.Translation(U(centre)) @ basis.to_4x4())
    obj.data.update()
    return sharpen(obj, 30)


def _dir(d):
    if isinstance(d, str):
        return {"x": (1, 0, 0), "y": (0, 1, 0), "z": (0, 0, 1),
                "-x": (-1, 0, 0), "-y": (0, -1, 0), "-z": (0, 0, -1)}[d]
    return d


def join(objs, name):
    objs = [o for o in objs if o is not None]
    ctx = bpy.context
    for o in ctx.scene.objects:
        o.select_set(False)
    for o in objs:
        o.select_set(True)
    ctx.view_layer.objects.active = objs[0]
    bpy.ops.object.join()
    obj = ctx.view_layer.objects.active
    obj.name = name
    obj.data.name = name
    return obj


_piece_counter = [0]


def duplicate(obj, matrix, name=None):
    """A copy of a finished piece moved by a Blender matrix (bolt patterns, arrays). Copies
    share their master's UV island (stacked UVs), so texture space is not spent on each."""
    me = obj.data
    if "piece_id" not in me.attributes:
        _piece_counter[0] += 1
        pid = me.attributes.new("piece_id", "INT", "CORNER")
        pid.data.foreach_set("value", [_piece_counter[0]] * len(me.loops))
        idx = me.attributes.new("piece_loop", "INT", "CORNER")
        idx.data.foreach_set("value", list(range(len(me.loops))))
    copy = me.copy()
    copy.transform(matrix)
    o = link(bpy.data.objects.new(name or obj.name + "_dup", copy))
    o["stacked"] = True
    return o


def unwrap_stacked(objs, name, margin=0.004, angle=62.0):
    """Join the pieces into one UV-unwrapped mesh; copies made by duplicate() take their
    master's UVs instead of islands of their own."""
    masters = [o for o in objs if o is not None and not o.get("stacked")]
    copies = [o for o in objs if o is not None and o.get("stacked")]
    joined = join(masters, name)
    uv_unwrap(joined, margin, angle)
    me = joined.data
    lut = {}
    if "piece_id" in me.attributes:
        n = len(me.loops)
        pid = [0] * n
        idx = [0] * n
        me.attributes["piece_id"].data.foreach_get("value", pid)
        me.attributes["piece_loop"].data.foreach_get("value", idx)
        uv = [0.0] * (2 * n)
        me.uv_layers.active.data.foreach_get("uv", uv)
        for i in range(n):
            if pid[i]:
                lut[(pid[i], idx[i])] = (uv[2 * i], uv[2 * i + 1])
    for c in copies:
        cm = c.data
        n = len(cm.loops)
        pid = [0] * n
        idx = [0] * n
        cm.attributes["piece_id"].data.foreach_get("value", pid)
        cm.attributes["piece_loop"].data.foreach_get("value", idx)
        layer = cm.uv_layers[0] if cm.uv_layers else cm.uv_layers.new(name=me.uv_layers.active.name)
        flat = []
        for i in range(n):
            flat.extend(lut[(pid[i], idx[i])])
        layer.data.foreach_set("uv", flat)
    obj = join([joined] + copies, name)
    for a in ("piece_id", "piece_loop"):
        if a in obj.data.attributes:
            obj.data.attributes.remove(obj.data.attributes[a])
    return obj


# ---------------------------------------------------------------- materials

class Mat:
    """A procedural material; its base colour and metallic value can be routed to emission
    for baking, which works for metals too (a diffuse-colour bake gives black for them)."""

    registry = {}

    def __init__(self, name):
        self.mat = bpy.data.materials.new(name)
        self.mat.use_nodes = True
        self.nt = self.mat.node_tree
        self.bsdf = self.nt.nodes["Principled BSDF"]
        coord = self.nt.nodes.new("ShaderNodeTexCoord")
        self.obj = coord.outputs["Object"]
        self.uv = coord.outputs["UV"]
        Mat.registry[self.mat.name] = self

    def node(self, kind, **inputs):
        n = self.nt.nodes.new(kind)
        for k, v in inputs.items():
            if isinstance(v, bpy.types.NodeSocket):
                self.nt.links.new(v, n.inputs[k])
            else:
                n.inputs[k].default_value = v
        return n

    def link(self, a, b):
        self.nt.links.new(a, b)

    def math(self, op, a, b=0.0, clamp=False):
        n = self.nt.nodes.new("ShaderNodeMath")
        n.operation = op
        n.use_clamp = clamp
        for i, v in enumerate((a, b)):
            if isinstance(v, bpy.types.NodeSocket):
                self.link(v, n.inputs[i])
            else:
                n.inputs[i].default_value = v
        return n.outputs[0]

    def xyz(self, coord=None):
        sep = self.nt.nodes.new("ShaderNodeSeparateXYZ")
        self.link(coord if coord is not None else self.obj, sep.inputs[0])
        return sep.outputs[0], sep.outputs[1], sep.outputs[2]

    def mix(self, fac, a, b):
        n = self.nt.nodes.new("ShaderNodeMix")
        n.data_type = "RGBA"
        for sock, v in ((n.inputs[0], fac), (n.inputs[6], a), (n.inputs[7], b)):
            if isinstance(v, bpy.types.NodeSocket):
                self.link(v, sock)
            elif isinstance(v, (int, float)):
                sock.default_value = v
            else:
                sock.default_value = tuple(v) if len(v) == 4 else (*v, 1.0)
        return n.outputs[2]

    def noise(self, scale, detail=4.0, rough=0.55, coord=None):
        n = self.node("ShaderNodeTexNoise", Scale=scale, Detail=detail, Roughness=rough)
        self.link(coord if coord is not None else self.obj, n.inputs["Vector"])
        return n.outputs["Fac"]

    def voronoi(self, scale, coord=None, feature="F1", out="Distance"):
        n = self.node("ShaderNodeTexVoronoi", Scale=scale)
        n.feature = feature
        self.link(coord if coord is not None else self.obj, n.inputs["Vector"])
        return n.outputs[out]

    def ramp(self, fac, a, b, lo=0.0, hi=1.0):
        """Map fac from [lo, hi] to [a, b], clamped."""
        n = self.nt.nodes.new("ShaderNodeMapRange")
        self.link(fac, n.inputs["Value"])
        n.inputs["From Min"].default_value = lo
        n.inputs["From Max"].default_value = hi
        n.inputs["To Min"].default_value = a
        n.inputs["To Max"].default_value = b
        n.clamp = True
        return n.outputs["Result"]

    def set(self, colour=None, metal=0.0, rough=0.5, height=None, strength=1.0, distance=0.002):
        b = self.bsdf
        for key, v in (("Base Color", colour), ("Metallic", metal), ("Roughness", rough)):
            if v is None:
                continue
            if isinstance(v, bpy.types.NodeSocket):
                self.link(v, b.inputs[key])
            elif key == "Base Color":
                b.inputs[key].default_value = (*v, 1.0)
            else:
                b.inputs[key].default_value = v
        if height is not None:
            bump = self.node("ShaderNodeBump", Strength=strength, Distance=distance)
            self.link(height, bump.inputs["Height"])
            self.link(bump.outputs["Normal"], b.inputs["Normal"])
        return self


def _wear(m, colour, amount, scale):
    dust = m.ramp(m.noise(scale, 6, 0.6), 0.0, amount, 0.5, 0.8)
    return dust, m.mix(dust, colour, (0.40, 0.38, 0.35))


def painted(name, colour, rough=0.45, wear=0.2, scale=1.0):
    """Painted metal: dusty patches, faint speckle, fine orange-peel bump."""
    m = Mat(name)
    dust, col = _wear(m, colour, wear, 4.0 * scale)
    col = m.mix(m.ramp(m.noise(220.0 * scale, 2, 0.5), 0.0, 0.06, 0.55, 0.8), col, (0.2, 0.2, 0.2))
    r = m.math("ADD", m.ramp(m.noise(30.0 * scale, 3), -0.08, 0.1), rough)
    r = m.math("ADD", r, m.math("MULTIPLY", dust, 0.6), clamp=True)
    h = m.math("MULTIPLY", m.noise(400.0 * scale, 2, 0.5), 0.3)
    return m.set(col, 0.0, r, h, 0.15, 0.001)


def metal(name, colour, rough=0.35, brushed="x", wear=0.18, scale=1.0):
    """Bare or anodised metal brushed along a Unity axis, with dusty smudges."""
    m = Mat(name)
    mapping = m.node("ShaderNodeMapping")
    m.link(m.obj, mapping.inputs["Vector"])
    stretch = {"x": (2.0, 300.0, 300.0), "y": (300.0, 300.0, 2.0), "z": (300.0, 2.0, 300.0)}[brushed]
    mapping.inputs["Scale"].default_value = tuple(s * scale for s in stretch)
    brush = m.noise(1.0, 3, 0.5, coord=mapping.outputs["Vector"])
    smudge = m.ramp(m.noise(9.0 * scale, 4, 0.55), 0.0, wear, 0.55, 0.85)
    col = m.mix(m.ramp(brush, 0.0, 0.1, 0.3, 0.7), colour, tuple(c * 0.85 for c in colour))
    col = m.mix(smudge, col, (0.36, 0.35, 0.33))
    r = m.math("ADD", m.ramp(brush, -0.025, 0.025), rough)
    r = m.math("ADD", r, m.math("MULTIPLY", smudge, 0.35), clamp=True)
    metallic = m.ramp(smudge, 1.0, 0.82, 0.0, max(wear, 1e-3))
    return m.set(col, metallic, r, m.math("MULTIPLY", brush, 0.15), 0.1, 0.0005)


def gold_foil(name, scale=1.0):
    """Multi-layer insulation: crinkled gold-coloured Kapton."""
    m = Mat(name)
    crinkle = m.voronoi(14.0 * scale, feature="F2", out="Distance")
    fine = m.noise(45.0 * scale, 4, 0.7)
    h = m.math("ADD", m.math("MULTIPLY", crinkle, 0.7), m.math("MULTIPLY", fine, 0.3))
    col = m.mix(m.ramp(fine, 0.0, 1.0, 0.3, 0.7), (0.55, 0.34, 0.09), (0.86, 0.62, 0.24))
    col = m.mix(m.ramp(crinkle, 0.0, 0.5, 0.0, 0.4), col, (0.35, 0.22, 0.07))
    return m.set(col, 1.0, m.ramp(crinkle, 0.15, 0.4), h, 0.6, 0.004)


def rubber(name, colour=(0.035, 0.035, 0.038), rough=0.72):
    m = Mat(name)
    n = m.noise(80.0, 3, 0.5)
    _, col = _wear(m, colour, 0.35, 6.0)
    return m.set(col, 0.0, m.ramp(n, rough - 0.08, rough + 0.08), m.math("MULTIPLY", n, 0.2), 0.2, 0.001)


def fabric(name, colour, weave=180.0, rough=0.85, wear=0.3):
    """Woven cloth (seat webbing, suit layers): a basket weave in object space."""
    m = Mat(name)
    x, y, z = m.xyz()
    a = m.math("SINE", m.math("MULTIPLY", m.math("ADD", x, y), weave))
    b = m.math("SINE", m.math("MULTIPLY", m.math("SUBTRACT", z, y), weave))
    h = m.math("MULTIPLY", m.math("ADD", a, b), 0.25)
    _, col = _wear(m, colour, wear, 5.0)
    col = m.mix(m.ramp(h, 0.0, 0.3, -0.5, 0.5), col, tuple(c * 0.75 for c in colour))
    return m.set(col, 0.0, rough, h, 0.25, 0.0008)


def sintered(name, colour=(0.33, 0.32, 0.30), scale=1.0):
    """Sintered regolith slab: pitted, dusty, fine aggregate."""
    m = Mat(name)
    pits = m.voronoi(25.0 * scale, out="Distance")
    agg = m.noise(90.0 * scale, 4, 0.7)
    dust = m.ramp(m.noise(1.5 * scale, 6, 0.6), 0.0, 0.25, 0.45, 0.8)
    col = m.mix(m.ramp(agg, 0.0, 0.5, 0.35, 0.7), colour, tuple(c * 1.25 for c in colour))
    col = m.mix(dust, col, tuple(1.25 * c for c in colour))
    h = m.math("ADD", m.ramp(pits, -0.6, 0.0, 0.0, 0.08), m.math("MULTIPLY", agg, 0.3))
    return m.set(col, 0.0, 0.92, h, 0.5, 0.003)


def plain(name, colour, metallic=0.0, rough=0.5):
    return Mat(name).set(colour, metallic, rough)


# ---------------------------------------------------------------- UVs, bake, export

def uv_unwrap(obj, margin=0.004, angle=62.0):
    ctx = bpy.context
    for o in ctx.scene.objects:
        o.select_set(False)
    obj.select_set(True)
    ctx.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(angle), island_margin=margin,
                             area_weight=0.0, correct_aspect=True, scale_to_bounds=False)
    bpy.ops.uv.pack_islands(rotate=True, margin=margin)
    bpy.ops.object.mode_set(mode="OBJECT")


def _route_to_emission(m, key):
    """Feed a BSDF input (its link or its value) into emission, for an EMIT bake."""
    b = m.bsdf
    src = b.inputs[key]
    dst = b.inputs["Emission Color"]
    for l in [l for l in m.nt.links if l.to_socket == dst]:
        m.nt.links.remove(l)
    links = [l for l in m.nt.links if l.to_socket == src]
    if links:
        m.link(links[0].from_socket, dst)
    else:
        v = src.default_value
        dst.default_value = (v, v, v, 1.0) if isinstance(v, float) else tuple(v)
    b.inputs["Emission Strength"].default_value = 1.0


def _clear_emission(m):
    b = m.bsdf
    dst = b.inputs["Emission Color"]
    for l in [l for l in m.nt.links if l.to_socket == dst]:
        m.nt.links.remove(l)
    dst.default_value = (0, 0, 0, 1)
    b.inputs["Emission Strength"].default_value = 0.0


def bake(obj, size, out_dir, name, ao_distance=0.25, ao_samples=64):
    """Bake every material of the object into one texture set and write the PNGs:
    <name>_Albedo (sRGB), <name>_Normal (tangent space, OpenGL), <name>_Mask (R metallic,
    G ambient occlusion, A smoothness)."""
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    margin = max(4, size // 128)
    scene.render.bake.margin = margin
    scene.render.bake.margin_type = "EXTEND"
    mats = [Mat.registry[m.name] for m in obj.data.materials]

    imgs = {}
    for kind in ("albedo", "normal", "ao", "rough", "metal"):
        img = bpy.data.images.new(f"{name}_{kind}", size, size, alpha=False, float_buffer=True)
        img.colorspace_settings.name = "Non-Color"
        imgs[kind] = img
    nodes = {}
    for m in mats:
        nodes[m] = m.nt.nodes.new("ShaderNodeTexImage")

    ctx = bpy.context
    for o in ctx.scene.objects:
        o.select_set(False)
    obj.select_set(True)
    ctx.view_layer.objects.active = obj

    def run(kind, bake_type, samples=1, **extra):
        for m in mats:
            nodes[m].image = imgs[kind]
            m.nt.nodes.active = nodes[m]
        scene.cycles.samples = samples
        bpy.ops.object.bake(type=bake_type, margin=margin, **extra)

    # Several samples per texel filter fine procedural patterns instead of aliasing them.
    for kind, key in (("albedo", "Base Color"), ("metal", "Metallic")):
        for m in mats:
            _route_to_emission(m, key)
        run(kind, "EMIT", 16)
    for m in mats:
        _clear_emission(m)
    run("normal", "NORMAL", 16, normal_space="TANGENT")
    run("rough", "ROUGHNESS", 16)
    world = bpy.data.worlds.get("Bake") or bpy.data.worlds.new("Bake")
    scene.world = world
    world.light_settings.distance = ao_distance
    run("ao", "AO", ao_samples)
    for m in mats:
        m.nt.nodes.remove(nodes[m])

    get = lambda k: np.array(imgs[k].pixels[:], dtype=np.float32).reshape(size, size, 4)
    os.makedirs(out_dir, exist_ok=True)
    paths = {
        "albedo": os.path.join(out_dir, f"{name}_Albedo.png"),
        "normal": os.path.join(out_dir, f"{name}_Normal.png"),
        "mask": os.path.join(out_dir, f"{name}_Mask.png"),
    }
    albedo = get("albedo")[..., :3]
    _save_png(paths["albedo"], albedo, size, srgb=True)
    _save_png(paths["normal"], get("normal")[..., :3], size)
    mask = np.stack([get("metal")[..., 0], get("ao")[..., 0],
                     np.zeros((size, size), np.float32), 1.0 - get("rough")[..., 0]], axis=-1)
    _save_png(paths["mask"], mask, size, alpha=True)
    stats = {
        "albedo_mean": [round(float(v), 3) for v in albedo.reshape(-1, 3).mean(0)],
        "metal_mean": round(float(mask[..., 0].mean()), 3),
        "ao_mean": round(float(mask[..., 1].mean()), 3),
        "smooth_mean": round(float(mask[..., 3].mean()), 3),
    }
    return paths, imgs, stats


def _save_png(path, data, size, srgb=False, alpha=False):
    """Write linear float pixels as an 8-bit PNG (sRGB-encoded when srgb)."""
    data = np.clip(data, 0.0, 1.0)
    if srgb:
        rgb = data[..., :3]
        rgb = np.where(rgb <= 0.0031308, rgb * 12.92, 1.055 * np.power(rgb, 1 / 2.4) - 0.055)
        data = np.concatenate([rgb, data[..., 3:]], axis=-1)
    if data.shape[-1] == 3:
        data = np.concatenate([data, np.ones(data.shape[:2] + (1,), np.float32)], axis=-1)
    img = bpy.data.images.new(os.path.basename(path), size, size, alpha=alpha)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(data.astype(np.float32).ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def baked_material(obj, paths, name):
    """Replace the object's materials with one that shows the written texture set (preview)."""
    m = Mat(name + "_baked")
    nt = m.nt

    def tex(path, cs):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(path)
        n.image.colorspace_settings.name = cs
        m.link(m.uv, n.inputs["Vector"])
        return n

    a = tex(paths["albedo"], "sRGB")
    nrm = tex(paths["normal"], "Non-Color")
    mask = tex(paths["mask"], "Non-Color")
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    m.link(mask.outputs["Color"], sep.inputs[0])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    m.link(nrm.outputs["Color"], nm.inputs["Color"])
    col = m.mix(sep.outputs[1], (0, 0, 0), a.outputs["Color"])
    m.link(col, m.bsdf.inputs["Base Color"])
    m.link(sep.outputs[0], m.bsdf.inputs["Metallic"])
    m.link(m.math("SUBTRACT", 1.0, mask.outputs["Alpha"]), m.bsdf.inputs["Roughness"])
    m.link(nm.outputs["Normal"], m.bsdf.inputs["Normal"])
    obj.data.materials.clear()
    obj.data.materials.append(m.mat)


def export_fbx(obj, out_dir, name):
    ctx = bpy.context
    for o in ctx.scene.objects:
        o.select_set(False)
    obj.select_set(True)
    ctx.view_layer.objects.active = obj
    obj.data.name = name
    path = os.path.join(out_dir, f"{name}.fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={"MESH"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="Z",
                             axis_up="Y", bake_space_transform=True,
                             mesh_smooth_type="OFF", use_tspace=False, use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False,
                             use_custom_props=False)
    return path


def triangles(obj):
    return sum(len(p.vertices) - 2 for p in obj.data.polygons)


def preview(obj, path, view=(2.2, 1.0, 2.6), sun=(14, 25), res=(960, 600), lens=50, target=None):
    """Low sun, black sky and a regolith-grey floor, as on the Moon."""
    scene = bpy.context.scene
    lo = min((obj.matrix_world @ Vector(c)).z for c in obj.bound_box)
    bpy.ops.mesh.primitive_plane_add(size=200, location=(0, 0, lo - 0.002))
    floor = bpy.context.active_object
    floor.data.materials.append(sintered("Floor", (0.16, 0.155, 0.15), 0.5).mat)
    bpy.ops.object.light_add(type="SUN")
    s = bpy.context.active_object
    el, az = math.radians(sun[0]), math.radians(sun[1])
    to_sun = Vector((math.cos(el) * math.cos(az), math.cos(el) * math.sin(az), math.sin(el)))
    s.rotation_euler = (-to_sun).to_track_quat("-Z", "Y").to_euler()
    s.data.energy = 4.0
    s.data.angle = math.radians(0.53)
    world = bpy.data.worlds.new("Space")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.02, 0.02, 0.022, 1)
    scene.world = world
    dims = obj.dimensions
    span = max(dims)
    c = sum((obj.matrix_world @ Vector(b) for b in obj.bound_box), Vector()) / 8 if target is None else U(target)
    cam_pos = c + U(view[0] * span, view[1] * span, view[2] * span) * 1.15
    bpy.ops.object.camera_add(location=cam_pos)
    cam = bpy.context.active_object
    cam.data.lens = lens
    cam.rotation_euler = (c - cam_pos).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.cycles.samples = 48
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.view_settings.view_transform = "AgX"
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)
    for o in (floor, s, cam):
        bpy.data.objects.remove(o)
    return path
