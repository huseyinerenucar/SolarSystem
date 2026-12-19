"""Procedural game props for the Moon scene: vehicle parts, the base mast, cargo, markers,
the supply depot and the rival rover.

Each prop is modelled in Unity coordinates and metres (see props_lib), joined into one mesh,
unwrapped and baked into one texture set (albedo, normal, mask), then exported as an FBX to
Assets/Graphics/Props/<Name>/. Unity's Tools > Props > Build Prop Library makes the
materials and the PropLibrary asset from that folder.

Run headless (one prop, several, or all):
    blender -b --factory-startup --python Tools/Blender/props.py -- \
        --only Wheel Crate [--out Assets/Graphics/Props] [--preview Logs/Props] [--tex-scale 1.0]

The same arguments always give the same files.
"""

import argparse
import json
import math
import os
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import props_lib as L  # noqa: E402

PROPS = {}


def prop(name, tex, ao=0.25, view=(2.2, 1.0, 2.6), sun=(14, 25), nominal=None, border=0.0):
    """Register a prop. nominal (Unity x, y, z, m) and border (m) make it a sliced prop: Unity
    stretches only what lies more than border inside the nominal box, so ends, edges and
    corners keep their size (PropLibrary.PlaceSliced)."""
    def wrap(fn):
        PROPS[name] = dict(fn=fn, tex=tex, ao=ao, view=view, sun=sun, nominal=nominal, border=border)
        return fn
    return wrap


def move(obj, offset):
    """A stacked copy moved by a Unity offset."""
    return L.duplicate(obj, Matrix.Translation(L.U(offset)))


def mirror_x(obj):
    """A stacked copy mirrored across Unity x = 0 (faces flipped back outward)."""
    o = L.duplicate(obj, Matrix.Scale(-1, 4, (1, 0, 0)))
    o.data.flip_normals()
    return o


def ring_copies(obj, count, axis="X", phase=0.0):
    """Copies of a finished piece turned about a Blender axis through the origin."""
    out = [obj]
    for i in range(1, count):
        out.append(L.duplicate(obj, Matrix.Rotation(phase + 2 * math.pi * i / count, 4, axis)))
    return out


# ---------------------------------------------------------------- test

@prop("AxisTest", 64, view=(1.5, 1.2, 2.0))
def axis_test():
    m = L.plain("Test", (0.5, 0.5, 0.5))
    return [L.box("X", (0.5, 0, 0), (0.2, 0.2, 0.2), m),
            L.box("Y", (0, 1.0, 0), (0.1, 0.1, 0.1), m),
            L.box("Z", (0, 0, 1.5), (0.05, 0.05, 0.05), m)]


# ---------------------------------------------------------------- vehicle parts

@prop("Wheel", 2048, ao=0.12, view=(1.6, 0.5, 1.0))
def wheel():
    """Wire-mesh wheel after the Apollo LRV's: woven zinc-plated steel tyre with titanium
    chevrons, spun aluminium discs, hub with its drive housing inboard. Radius 0.4 m,
    width 0.23 m, axle along x, outer face toward +x."""
    mesh = L.Mat("WireMesh")
    ang = mesh.math("ARCTAN2", mesh.xyz()[2], mesh.xyz()[1])
    x = mesh.xyz()[0]
    d1 = mesh.math("ABSOLUTE", mesh.math("SINE", mesh.math("ADD", mesh.math("MULTIPLY", ang, 100.0),
                                                           mesh.math("MULTIPLY", x, 250.0))))
    d2 = mesh.math("ABSOLUTE", mesh.math("SINE", mesh.math("SUBTRACT", mesh.math("MULTIPLY", ang, 100.0),
                                                           mesh.math("MULTIPLY", x, 250.0))))
    wire = mesh.ramp(mesh.math("MINIMUM", d1, d2), 1.0, 0.0, 0.05, 0.5)
    dust = mesh.ramp(mesh.noise(7.0, 6, 0.6), 0.0, 0.5, 0.45, 0.8)
    col = mesh.mix(wire, (0.025, 0.024, 0.023), (0.52, 0.52, 0.50))
    col = mesh.mix(dust, col, (0.33, 0.31, 0.29))
    mesh.set(col, mesh.math("MULTIPLY", wire, mesh.math("SUBTRACT", 1.0, dust)),
             mesh.ramp(wire, 0.9, 0.42), wire, 0.8, 0.003)

    titanium = L.metal("Titanium", (0.56, 0.55, 0.53), 0.38, "x", 0.3, 2.0)
    alu = L.metal("SpunAluminium", (0.72, 0.72, 0.73), 0.42, "y", 0.03, 3.0)
    hub = L.metal("HubAnodised", (0.16, 0.16, 0.17), 0.42, "x", 0.15)
    steel = L.metal("Bolt", (0.5, 0.5, 0.52), 0.3, "x", 0.1)
    housing = L.painted("DriveHousing", (0.72, 0.71, 0.68), 0.5, 0.35)

    parts = []
    outer = [(-0.115, 0.335), (-0.113, 0.372), (-0.104, 0.392), (-0.088, 0.400), (0.088, 0.400),
             (0.104, 0.392), (0.113, 0.372), (0.115, 0.335)]
    inner = [(0.107, 0.335), (0.105, 0.368), (0.098, 0.384), (0.085, 0.392), (-0.085, 0.392),
             (-0.098, 0.384), (-0.105, 0.368), (-0.107, 0.335)]
    parts.append(L.lathe("Tyre", outer + inner, mesh, "x", segs=72, sharp=60))
    parts.append(L.tube("Rim", (0, 0, 0), "x", 0.338, 0.322, 0.21, alu, 72))
    for s in (-1, 1):
        parts.append(L.tube(f"Flange{s}", (s * 0.108, 0, 0), "x", 0.347, 0.322, 0.012, alu, 72))
    parts.append(L.lathe("DiscOuter", [(0.075, 0.08), (0.07, 0.15), (0.05, 0.26), (0.03, 0.326),
                                       (0.023, 0.326), (0.043, 0.26), (0.063, 0.15), (0.068, 0.08)],
                         alu, "x", segs=48))
    parts.append(L.lathe("DiscInner", [(-0.06, 0.08), (-0.055, 0.2), (-0.036, 0.326),
                                       (-0.029, 0.326), (-0.048, 0.2), (-0.053, 0.08)],
                         alu, "x", segs=48))
    # Six radial stiffening ribs pressed into the outer disc.
    for i in range(6):
        a = 2 * math.pi * i / 6
        rib = L.curve_tube(f"Rib{i}", [(0.072, 0.1, 0), (0.062, 0.18, 0), (0.046, 0.27, 0)], 0.006,
                           alu, verts=6, resolution=3)
        rib.data.transform(Matrix.Rotation(a, 4, "X"))
        parts.append(rib)
    parts.append(L.cylinder("Hub", (0, 0, 0), "x", 0.085, 0.17, hub, 32, 0.006))
    parts.append(L.cylinder("HubCap", (0.095, 0, 0), "x", 0.062, 0.03, alu, 32, 0.004))
    parts.append(L.cone("Dome", (0.12, 0, 0), "x", 0.045, 0.028, 0.022, hub, 32, 0.003))
    bolt = L.cylinder("Bolt", (0.112, 0.05, 0), "x", 0.0075, 0.012, steel, 6, 0.0015)
    parts += ring_copies(bolt, 8, "X")
    # Inboard traction-drive housing with cooling fins.
    parts.append(L.cylinder("Drive", (-0.118, 0, 0), "x", 0.095, 0.05, housing, 40, 0.005))
    fin = L.box("Fin", (-0.118, 0.1, 0), (0.044, 0.012, 0.006), housing, 0.0015, 1)
    parts += ring_copies(fin, 12, "X")
    # Chevrons: titanium strips riveted over half of the tread, bent onto the tyre.
    def tread_radius(x):
        ax = abs(x)
        return 0.4 if ax < 0.088 else 0.4 - 0.008 * min(1.0, (ax - 0.088) / 0.016)

    arms = []
    for s in (-1, 1):
        a = L.box(f"Chevron{s}", (s * 0.04, 0.40225, -0.027), (0.094, 0.0045, 0.03),
                  titanium, 0.0015, 1, rot=(0, s * 35, 0))
        for v in a.data.vertices:
            h = v.co.z - 0.4
            r = tread_radius(v.co.x) + h
            t = v.co.y / 0.4
            v.co.y, v.co.z = r * math.sin(t), r * math.cos(t)
        arms.append(a)
    for a in arms:
        parts += ring_copies(a, 24, "X")
    return parts


def box_edges(size, t, mat, bev=0.004, centre=(0, 0, 0)):
    """The twelve edges of a box (Unity size), each a square bar t thick lying inside it;
    the bars along one axis share one UV island."""
    sx, sy, sz = (v / 2 - t / 2 for v in size)
    cx, cy, cz = centre
    out = []
    for axis, length, (a, b) in (("x", size[0] - 2 * t, (sy, sz)), ("y", size[1] - 2 * t, (sx, sz)),
                                 ("z", size[2], (sx, sy))):
        if axis == "x":
            master = L.box("EdgeX", (cx, cy + a, cz + b), (length, t, t), mat, bev, 2)
            mirrors = ((1, -1, 1), (1, 1, -1), (1, -1, -1))
        elif axis == "y":
            master = L.box("EdgeY", (cx + a, cy, cz + b), (t, length, t), mat, bev, 2)
            mirrors = ((-1, 1, 1), (1, 1, -1), (-1, 1, -1))
        else:
            master = L.box("EdgeZ", (cx + a, cy + b, cz), (t, t, length), mat, bev, 2)
            mirrors = ((-1, 1, 1), (1, -1, 1), (-1, -1, 1))
        out.append(master)
        for mx, my, mz in mirrors:
            m = (Matrix.Translation(L.U(cx, cy, cz)) @ Matrix.Diagonal((mx, mz, my, 1.0))
                 @ Matrix.Translation(-L.U(cx, cy, cz)))
            o = L.duplicate(master, m)
            if mx * my * mz < 0:
                o.data.flip_normals()
            out.append(o)
    return out


def frame_metal():
    return L.metal("FrameAluminium", (0.66, 0.66, 0.67), 0.42, "z", 0.12, 1.5)


def white_paint():
    return L.painted("WhitePaint", (0.74, 0.73, 0.70), 0.5, 0.25)


def dark_anodised():
    return L.metal("DarkAnodised", (0.06, 0.06, 0.065), 0.45, "z", 0.15)


@prop("Beam", 1024, ao=0.1, view=(1.4, 0.9, 1.6), nominal=(0.25, 0.25, 1.0), border=0.14)
def beam(al=None):
    """250 x 250 mm aluminium box beam along z with bolted end flanges and a T-slot down the
    middle of each face. Sliced: only its middle stretches with the length."""
    al = al or frame_metal()
    slot = dark_anodised()
    bolt = L.metal("Bolt", (0.5, 0.5, 0.52), 0.3, "x", 0.1)
    parts = [L.box("Body", (0, 0, 0), (0.24, 0.24, 0.96), al, 0.012, 3)]
    for z in (-1, 1):
        parts.append(L.box(f"Flange{z}", (0, 0, z * 0.488), (0.25, 0.25, 0.024), al, 0.004, 2))
    # T-slots: a dark channel strip proud of each face, running between the flanges.
    s0 = L.box("SlotY", (0, 0.1215, 0), (0.03, 0.004, 0.94), slot, 0.0012, 1)
    parts += [s0, L.duplicate(s0, Matrix.Rotation(math.pi, 4, "Y"))]
    s1 = L.box("SlotX", (0.1215, 0, 0), (0.004, 0.03, 0.94), slot, 0.0012, 1)
    parts += [s1, L.duplicate(s1, Matrix.Rotation(math.pi, 4, "Y"))]
    # Four bolts on each end flange; the far end's are the near end's turned about y.
    b = L.cylinder("Bolt", (0.09, 0.09, 0.503), "z", 0.008, 0.008, bolt, 6, 0.0015)
    near = [b] + [move(b, (x - 0.09, y - 0.09, 0)) for x, y in ((-0.09, 0.09), (0.09, -0.09), (-0.09, -0.09))]
    parts += near
    parts += [L.duplicate(o, Matrix.Rotation(math.pi, 4, "Z")) for o in near]
    return parts


@prop("BeamSteel", 1024, ao=0.1, view=(1.4, 0.9, 1.6), nominal=(0.25, 0.25, 1.0), border=0.14)
def beam_steel():
    """The steel beam: the same section in grey primer over mild steel."""
    return beam(L.painted("SteelPrimer", (0.24, 0.25, 0.26), 0.55, 0.3))


@prop("MastTube", 512, ao=0.05, view=(0.6, 0.4, 0.9), nominal=(0.06, 0.06, 1.25), border=0.06)
def mast_tube():
    """60 mm aluminium tube along z with clamped collars at both ends. Sliced."""
    al = L.metal("TubeAluminium", (0.7, 0.7, 0.71), 0.35, "z", 0.08)
    dark = dark_anodised()
    parts = [L.cylinder("Tube", (0, 0, 0), "z", 0.028, 1.2, al, 24, 0.002)]
    for z in (-1, 1):
        parts.append(L.cylinder(f"Collar{z}", (0, 0, z * 0.6), "z", 0.031, 0.05, dark, 24, 0.002))
        parts.append(L.box(f"Clamp{z}", (0.034, 0, z * 0.6), (0.012, 0.016, 0.04), dark, 0.002, 1))
    return parts


@prop("Deck", 1024, ao=0.12, view=(1.6, 1.3, 1.9))
def deck():
    """1 x 0.25 x 1 m cargo deck: an aluminium frame round a honeycomb panel with a tread
    plate top, and two tie-down rails."""
    al = frame_metal()
    tread = L.Mat("TreadPlate")
    # Object space is Blender's: the deck's top is the x-y plane.
    x, y, z = tread.xyz()
    a = tread.math("SINE", tread.math("MULTIPLY", tread.math("ADD", x, y), 90.0))
    b = tread.math("SINE", tread.math("MULTIPLY", tread.math("SUBTRACT", x, y), 90.0))
    # Raised lugs where both sines peak; the plate between them is duller.
    bump = tread.ramp(tread.math("MULTIPLY", a, b), 0.0, 1.0, 0.45, 0.8)
    dust = tread.ramp(tread.noise(18.0, 4, 0.5), 0.0, 0.12, 0.6, 0.85)
    col = tread.mix(dust, tread.mix(bump, (0.42, 0.42, 0.43), (0.66, 0.66, 0.67)), (0.36, 0.35, 0.33))
    tread.set(col, tread.ramp(dust, 0.9, 0.6), tread.ramp(bump, 0.6, 0.3), bump, 1.0, 0.003)
    side = L.Mat("Honeycomb")
    hx = side.voronoi(120.0, feature="F1", out="Distance")
    side.set(side.mix(side.ramp(hx, 0.0, 1.0, 0.0, 0.4), (0.3, 0.3, 0.3), (0.55, 0.55, 0.56)), 0.8,
             0.5, hx, 0.4, 0.002)
    rail = dark_anodised()
    parts = [L.box("Panel", (0, 0, 0), (0.97, 0.22, 0.97), side, 0.002, 1),
             L.box("Top", (0, 0.1135, 0), (0.95, 0.008, 0.95), tread, 0.002, 1)]
    parts += box_edges((1.0, 0.25, 1.0), 0.035, al, 0.005)
    r = L.box("Rail", (0.34, 0.124, 0), (0.035, 0.012, 0.9), rail, 0.003, 1)
    parts += [r, L.duplicate(r, Matrix.Rotation(math.pi, 4, "Z"))]
    # Tie-down slots along the rails: dark recesses suggested by small raised bars.
    stud = L.box("Stud", (0.34, 0.1315, -0.4), (0.02, 0.003, 0.012), rail, 0.001, 1)
    parts.append(stud)
    for i in range(1, 9):
        parts.append(move(stud, (0, 0, 0.1 * i)))
    for i in range(9):
        parts.append(L.duplicate(stud, Matrix.Translation(L.U(-0.68, 0, 0.1 * i))))
    return parts


@prop("Battery", 1024, ao=0.12, view=(1.6, 1.3, -1.9))
def battery():
    """1 x 0.25 x 1 m battery bay: a box wrapped in gold multi-layer insulation, a white
    radiator top of mirror tiles, a connector panel at the back and lashing rings. Nothing
    stands more than 2 cm out of its 1 x 0.25 x 1 m cell, where beams meet it."""
    foil = L.gold_foil("MLI", 1.2)
    tile = L.Mat("RadiatorTile")
    x, y, z = tile.xyz()
    gx = tile.ramp(tile.math("ABSOLUTE", tile.math("SINE", tile.math("MULTIPLY", x, 31.4))), 0.0, 1.0, 0.0, 0.08)
    gz = tile.ramp(tile.math("ABSOLUTE", tile.math("SINE", tile.math("MULTIPLY", y, 31.4))), 0.0, 1.0, 0.0, 0.08)
    grid = tile.math("MULTIPLY", gx, gz)
    dust = tile.ramp(tile.noise(6.0, 6, 0.6), 0.0, 0.35, 0.5, 0.8)
    col = tile.mix(dust, tile.mix(grid, (0.2, 0.2, 0.2), (0.86, 0.86, 0.85)), (0.4, 0.38, 0.35))
    tile.set(col, 0.0, tile.ramp(grid, 0.6, 0.12), grid, 0.3, 0.001)
    al = frame_metal()
    dark = dark_anodised()
    conn = L.metal("ConnectorSteel", (0.55, 0.55, 0.56), 0.3, "x", 0.1)
    parts = [L.box("Body", (0, -0.01, 0), (0.975, 0.21, 0.975), foil, 0.015, 3),
             L.box("Radiator", (0, 0.107, 0), (0.95, 0.02, 0.95), tile, 0.003, 1)]
    parts += box_edges((1.0, 0.25, 1.0), 0.03, al, 0.005)
    parts.append(L.box("ConnectorPanel", (0.25, 0.0, -0.499), (0.3, 0.14, 0.006), dark, 0.002, 1))
    plug = L.cylinder("Plug", (0.16, 0.0, -0.512), "z", 0.022, 0.012, conn, 16, 0.003)
    parts += [plug, move(plug, (0.09, 0, 0)), move(plug, (0.18, 0, 0))]
    pts = [(0.44, 0.135 + 0.016 * math.sin(2 * math.pi * k / 8), 0.44 + 0.016 * math.cos(2 * math.pi * k / 8))
           for k in range(8)]
    ring = L.curve_tube("Ring", pts, 0.004, conn, cyclic=True, verts=6, resolution=3)
    parts.append(ring)
    for rz in (1, 2, 3):
        parts.append(L.duplicate(ring, Matrix.Rotation(rz * math.pi / 2, 4, "Z")))
    return parts


@prop("WheelArm", 1024, ao=0.1, view=(2.0, 0.8, 2.4))
def wheel_arm():
    """The suspension at a wheel part's inner end: a bracket on the frame, upper and lower
    tubular wishbones to the steering upright, and a coil-over damper. The wheel's hub
    meets the upright near x = 0.3."""
    al = frame_metal()
    dark = dark_anodised()
    spring = L.painted("SpringPaint", (0.55, 0.12, 0.05), 0.4, 0.2)
    chrome = L.metal("DamperRod", (0.8, 0.8, 0.8), 0.15, "y", 0.03)
    parts = [L.box("Bracket", (0.02, -0.02, 0), (0.04, 0.2, 0.22), al, 0.006, 2)]
    for y in (0.04, -0.09):
        for z in (-1, 1):
            parts.append(L.rod(f"Wish{y}{z}", (0.04, y, z * 0.08), (0.28, y - 0.08, 0.0), 0.012, al, 10))
    parts.append(L.box("Upright", (0.29, -0.12, 0), (0.04, 0.2, 0.05), dark, 0.006, 2))
    parts.append(L.cylinder("Kingpin", (0.29, -0.12, 0), "y", 0.012, 0.24, chrome, 12, 0.002))
    # Coil-over: damper body, rod and a helix of the spring.
    parts.append(L.cylinder("DamperBody", (0.2, -0.07, 0.0), (0.2, -1, 0), 0.02, 0.16, dark, 16, 0.003))
    parts.append(L.cylinder("DamperRod", (0.17, 0.05, 0.0), (0.2, -1, 0), 0.008, 0.12, chrome, 10, 0.001))
    a, b = Vector((0.17, 0.08, 0.0)), Vector((0.215, -0.15, 0.0))
    d = (b - a)
    side = d.cross(Vector((0, 0, 1))).normalized()
    pts = []
    for i in range(0, 7 * 8 + 1):
        t = i / (7 * 8)
        ang = 2 * math.pi * 7 * t
        c = a + d * t + side * (0.03 * math.cos(ang)) + Vector((0, 0, 0.03 * math.sin(ang)))
        pts.append(tuple(c))
    parts.append(L.curve_tube("Spring", pts, 0.005, spring, verts=6, resolution=2))
    parts.append(L.cylinder("SpringSeat", (0.171, 0.075, 0), (0.2, -1, 0), 0.038, 0.008, dark, 20, 0.002))
    return parts


@prop("Seat", 1024, ao=0.15, view=(1.3, 1.0, 1.6))
def seat():
    """A folding seat after the LRV's: a bent aluminium tube frame with nylon webbing and a
    footrest. Origin at the seat part's: the seat pan near y = 0.3."""
    tube = L.metal("SeatTube", (0.7, 0.7, 0.71), 0.35, "x", 0.12)
    web = L.fabric("Webbing", (0.62, 0.6, 0.55), 160.0, 0.85, 0.35)
    parts = []
    for sx in (-1, 1):
        x = sx * 0.27
        parts.append(L.curve_tube(f"Side{sx}", [(x, 0.0, 0.27), (x, 0.28, 0.27), (x, 0.3, 0.24),
                                                (x, 0.3, -0.24), (x, 0.32, -0.28), (x, 0.98, -0.3)],
                                  0.014, tube, verts=10, resolution=6, poly=False))
        parts.append(L.rod(f"Leg{sx}", (x, 0.0, -0.27), (x, 0.3, -0.27), 0.013, tube, 10))
        parts.append(L.box(f"Foot{sx}", (x, 0.008, 0), (0.05, 0.016, 0.6), tube, 0.004, 1))
    for z in (0.25, -0.25):
        parts.append(L.rod(f"Cross{z}", (-0.27, 0.3, z), (0.27, 0.3, z), 0.012, tube, 10))
    parts.append(L.rod("TopBar", (-0.27, 0.98, -0.3), (0.27, 0.98, -0.3), 0.012, tube, 10))
    parts.append(L.box("Pan", (0, 0.302, 0), (0.52, 0.008, 0.5), web, 0.003, 1))
    parts.append(L.box("Back", (0, 0.65, -0.29), (0.52, 0.6, 0.008), web, 0.003, 1, rot=(-2, 0, 0)))
    return parts


@prop("Camera", 512, ao=0.06, view=(2.0, 1.2, 2.6))
def camera():
    """Remote-driving camera on a pan-tilt head: a finned white housing, a lens barrel with a
    sun hood looking along +z, on a short pedestal. Origin at its mounting face."""
    white = white_paint()
    dark = dark_anodised()
    glass = L.plain("Lens", (0.02, 0.025, 0.03), 0.0, 0.05)
    parts = [L.cylinder("Pedestal", (0, 0.0125, 0), "y", 0.03, 0.025, dark, 20, 0.003),
             L.cylinder("PanRing", (0, 0.03, 0), "y", 0.05, 0.012, dark, 24, 0.002),
             L.box("Housing", (0, 0.125, -0.01), (0.26, 0.17, 0.22), white, 0.02, 3)]
    for sx in (-1, 1):
        parts.append(L.box(f"Yoke{sx}", (sx * 0.14, 0.11, -0.01), (0.02, 0.15, 0.12), dark, 0.005, 2))
    fin = L.box("Fin", (0, 0.215, -0.08), (0.22, 0.012, 0.006), white, 0.002, 1)
    parts.append(fin)
    for i in range(1, 5):
        parts.append(move(fin, (0, 0, 0.03 * i)))
    parts.append(L.cylinder("Barrel", (0, 0.125, 0.12), "z", 0.055, 0.05, dark, 24, 0.004))
    parts.append(L.tube("Hood", (0, 0.125, 0.16), "z", 0.06, 0.055, 0.04, dark, 24))
    parts.append(L.cylinder("Glass", (0, 0.125, 0.146), "z", 0.045, 0.003, glass, 24, 0.0))
    return parts


@prop("Receiver", 512, ao=0.06, view=(0.8, 0.3, 1.0))
def receiver():
    """Radio receiver: a finned white box and a whip antenna on a spring base, with a loading
    coil, reaching to y = 1.5."""
    white = white_paint()
    dark = dark_anodised()
    whip = L.metal("Whip", (0.6, 0.6, 0.62), 0.3, "y", 0.05)
    parts = [L.box("Box", (0, 0.07, 0), (0.2, 0.14, 0.2), white, 0.012, 2)]
    fin = L.box("Fin", (0.106, 0.07, -0.075), (0.012, 0.12, 0.006), white, 0.002, 1)
    parts.append(fin)
    for i in range(1, 6):
        parts.append(move(fin, (0, 0, 0.03 * i)))
    parts.append(L.cylinder("Base", (0, 0.155, 0), "y", 0.03, 0.03, dark, 16, 0.003))
    pts = [(0.014 * math.cos(2 * math.pi * 6 * t / 48), 0.17 + 0.06 * t / 48,
            0.014 * math.sin(2 * math.pi * 6 * t / 48)) for t in range(49)]
    parts.append(L.curve_tube("SpringBase", pts, 0.003, whip, verts=6, resolution=2))
    parts.append(L.cylinder("Whip", (0, 0.86, 0), "y", 0.005, 1.3, whip, 8, 0.0))
    parts.append(L.cylinder("Coil", (0, 0.7, 0), "y", 0.012, 0.08, dark, 12, 0.002))
    parts.append(L.sphere("Tip", (0, 1.512, 0), 0.008, dark, segs=10, rings=6))
    return parts


@prop("Driver", 2048, ao=0.12, view=(1.6, 1.4, 2.2), sun=(18, 35))
def driver():
    """A seated astronaut in a white suit with a life-support backpack and a gold visor, after
    the Apollo A7LB suit. Origin at the seat part's; matches PlayerFleet.BuildDriver's boxes."""
    suit = L.fabric("SuitFabric", (0.82, 0.81, 0.78), 140.0, 0.8, 0.4)
    trim = L.fabric("SuitTrim", (0.6, 0.6, 0.6), 180.0, 0.75, 0.3)
    plss = L.painted("PLSSCover", (0.8, 0.79, 0.76), 0.55, 0.3)
    metal = L.metal("SuitFittings", (0.62, 0.62, 0.64), 0.3, "x", 0.1)
    blue = L.metal("FittingRed", (0.45, 0.06, 0.05), 0.4, "x", 0.1)
    glove = L.fabric("Glove", (0.2, 0.2, 0.21), 300.0, 0.6, 0.2)
    boot = L.rubber("Boot", (0.72, 0.71, 0.68), 0.8)
    visor = L.Mat("GoldVisor")
    visor.set((0.95, 0.68, 0.25), 1.0, 0.06)
    shell = L.Mat("HelmetShell")
    shell.set((0.04, 0.045, 0.05), 0.0, 0.04)
    parts = []
    # Torso: a lathe round the spine, wider at the chest.
    parts.append(L.lathe("Torso", [(-0.32, 0.0), (-0.32, 0.15), (-0.2, 0.19), (0.0, 0.2), (0.18, 0.22),
                                   (0.28, 0.2), (0.32, 0.12), (0.33, 0.0)],
                         suit, "y", centre=(0, 0.67, -0.03), segs=28, sharp=80))
    parts[-1].data.transform(Matrix.Translation(L.U(0, 0.67, -0.03)) @ Matrix.Diagonal((1.0, 0.72, 1.0, 1.0))
                             @ Matrix.Translation(L.U(0, -0.67, 0.03)))
    parts.append(L.cylinder("NeckRing", (0, 0.99, -0.03), "y", 0.12, 0.04, metal, 28, 0.006))
    parts.append(L.box("ChestUnit", (0, 0.72, 0.15), (0.24, 0.14, 0.08), plss, 0.015, 2))
    for i, x in enumerate((-0.06, 0.0, 0.06)):
        parts.append(L.cylinder(f"Knob{i}", (x, 0.75, 0.195), "z", 0.012, 0.012, blue if i == 1 else metal, 12, 0.002))
    # Helmet: a clear bubble shows as a dark glossy shell, the gold visor over its front half.
    parts.append(L.sphere("Helmet", (0, 1.13, -0.03), 0.165, shell, segs=32, rings=18))
    vis = L.sphere("Visor", (0, 1.13, -0.03), 0.172, visor, segs=32, rings=18)
    me = vis.data
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(me)
    cy = L.U(0, 1.13, -0.03)
    kill = [f for f in bm.faces if (f.calc_center_median() - cy).y < 0.02 or (f.calc_center_median() - cy).z < -0.11]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bmesh.ops.solidify(bm, geom=bm.faces[:], thickness=0.006)
    bm.to_mesh(me)
    bm.free()
    parts.append(vis)
    parts.append(L.tube("VisorFrame", (0, 1.13, -0.03), "y", 0.178, 0.168, 0.03, metal, 32))
    # Backpack (PLSS) with the oxygen purge unit on top.
    parts.append(L.box("PLSS", (0, 0.84, -0.42), (0.48, 0.62, 0.22), plss, 0.03, 3))
    parts.append(L.box("OPS", (0, 1.2, -0.43), (0.4, 0.12, 0.18), plss, 0.025, 3))
    parts.append(L.box("PLSSPanel", (0, 0.8, -0.535), (0.36, 0.4, 0.012), trim, 0.004, 1))
    for sx in (-1, 1):
        x = sx * 0.13
        parts.append(L.curve_tube(f"Hose{sx}", [(x, 0.62, 0.17), (x * 1.6, 0.55, 0.05), (x * 1.9, 0.7, -0.25),
                                                (x * 1.3, 0.75, -0.32)], 0.017, blue if sx > 0 else trim,
                                  verts=10, resolution=8))
        # Arms: shoulder, elbow, wrist; hands resting forward on the thighs.
        parts.append(L.curve_tube(f"Arm{sx}", [(sx * 0.25, 0.9, -0.03), (sx * 0.3, 0.74, 0.02),
                                               (sx * 0.29, 0.6, 0.12), (sx * 0.23, 0.55, 0.36)],
                                  0.065, suit, verts=14, resolution=8))
        parts.append(L.cylinder(f"Cuff{sx}", (sx * 0.228, 0.548, 0.385), (sx * -0.2, -0.15, 1), 0.052, 0.03, metal, 18, 0.004))
        parts.append(L.sphere(f"Hand{sx}", (sx * 0.22, 0.54, 0.44), 0.05, glove, scale=(0.8, 0.7, 1.2), segs=16, rings=10))
        parts.append(L.sphere(f"Shoulder{sx}", (sx * 0.23, 0.9, -0.03), 0.09, suit, segs=20, rings=12))
        # Legs: hip, knee, ankle; boots on the footrest.
        parts.append(L.curve_tube(f"Leg{sx}", [(sx * 0.11, 0.42, 0.02), (sx * 0.115, 0.41, 0.3),
                                               (sx * 0.12, 0.37, 0.56), (sx * 0.12, 0.2, 0.63), (sx * 0.12, 0.07, 0.64)],
                                  0.085, suit, verts=14, resolution=8))
        parts.append(L.sphere(f"Knee{sx}", (sx * 0.12, 0.38, 0.55), 0.09, trim, segs=18, rings=10))
        parts.append(L.box(f"Boot{sx}", (sx * 0.12, 0.05, 0.7), (0.13, 0.1, 0.28), boot, 0.035, 3))
    parts.append(L.box("Hips", (0, 0.42, 0.0), (0.38, 0.2, 0.3), suit, 0.08, 3))
    return parts


@prop("BaseMast", 2048, ao=0.4, view=(1.0, 0.12, 1.4), sun=(14, 25))
def base_mast():
    """The first base's 15 m communications mast: a triangular aluminium lattice on a sintered
    regolith footing, an omni antenna and a small dish on top, a solar panel and the life
    support station (oxygen racks and a hose reel) at its foot. Origin at the ground point."""
    al = L.metal("LatticeAluminium", (0.68, 0.68, 0.69), 0.4, "y", 0.12, 1.0)
    foot = L.sintered("Footing", SINTER)
    white = white_paint()
    dark = dark_anodised()
    gold = L.gold_foil("MastMLI", 2.0)
    cell = L.Mat("SolarCell")
    x, y, z = cell.xyz()
    gx = cell.ramp(cell.math("ABSOLUTE", cell.math("SINE", cell.math("MULTIPLY", x, 40.0))), 0.0, 1.0, 0.0, 0.06)
    gz = cell.ramp(cell.math("ABSOLUTE", cell.math("SINE", cell.math("MULTIPLY", y, 40.0))), 0.0, 1.0, 0.0, 0.06)
    g = cell.math("MULTIPLY", gx, gz)
    cell.set(cell.mix(g, (0.6, 0.6, 0.62), (0.02, 0.03, 0.08)), cell.math("SUBTRACT", 1.0, g), cell.ramp(g, 0.4, 0.15), g, 0.2, 0.001)
    tank = L.painted("TankPaint", (0.15, 0.32, 0.58), 0.45, 0.3)
    # As deep as the primitive footing that collides (0.6 m centred on the ground point).
    parts = [L.box("Footing", (0, 0.0, 0), (1.6, 0.6, 1.6), foot, 0.05, 2)]
    parts.append(L.box("BasePlate", (0, 0.31, 0), (0.9, 0.03, 0.9), al, 0.006, 1))
    r = 0.33
    legs = [(r * math.cos(a), r * math.sin(a)) for a in (math.pi / 2, math.pi / 2 + 2 * math.pi / 3, math.pi / 2 + 4 * math.pi / 3)]
    section = []
    h = 1.5
    for i, (x0, z0) in enumerate(legs):
        x1, z1 = legs[(i + 1) % 3]
        section.append(L.rod(f"Leg{i}", (x0, 0.0, z0), (x0, h, z0), 0.03, al, 10))
        section.append(L.rod(f"Ring{i}", (x0, 0.0, z0), (x1, 0.0, z1), 0.014, al, 8))
        section.append(L.rod(f"Diag{i}", (x0, 0.0, z0), (x1, h, z1), 0.011, al, 8))
    base = []
    for o in section:
        o.data.transform(Matrix.Translation(L.U(0, 0.32, 0)))
        base.append(o)
    parts += base
    for k in range(1, 10):
        for o in base:
            parts.append(move(o, (0, k * h, 0)))
    top = 0.32 + 10 * h
    for i, (x0, z0) in enumerate(legs):
        x1, z1 = legs[(i + 1) % 3]
        parts.append(L.rod(f"TopRing{i}", (x0, top, z0), (x1, top, z1), 0.014, al, 8))
    parts.append(L.box("TopPlate", (0, top + 0.02, 0), (0.6, 0.03, 0.6), al, 0.006, 1))
    parts.append(L.cylinder("Omni", (0, top + 0.6, 0), "y", 0.035, 1.1, white, 16, 0.006))
    parts.append(L.sphere("Beacon", (0, top + 1.18, 0), 0.05, L.plain("BeaconLens", (0.8, 0.15, 0.1), 0.0, 0.2), segs=12, rings=8))
    # A small dish on an arm, and the radio box under it in gold insulation.
    parts.append(L.lathe("Dish", [(0.0, 0.0), (0.06, 0.25), (0.075, 0.33), (0.08, 0.33), (0.065, 0.25), (0.012, 0.0)],
                         white, "z", centre=(0.0, top - 0.3, 0.55), segs=36, sharp=70))
    parts.append(L.rod("DishArm", (0.0, top - 0.3, 0.25), (0.0, top - 0.3, 0.55), 0.02, al, 8))
    parts.append(L.rod("Feed", (0.0, top - 0.3, 0.55), (0.0, top - 0.3, 0.78), 0.008, dark, 6))
    parts.append(L.box("RadioBox", (0.0, top - 0.75, 0.0), (0.32, 0.4, 0.32), gold, 0.02, 2))
    # A solar panel on its own arm, tilted.
    parts.append(L.box("Panel", (-0.9, 4.5, 0.0), (1.0, 0.03, 0.7), cell, 0.004, 1, rot=(0, 0, 50)))
    parts.append(L.box("PanelFrame", (-0.9, 4.5, 0.0), (1.04, 0.02, 0.74), al, 0.004, 1, rot=(0, 0, 50)))
    parts.append(L.rod("PanelArm", (-0.33, 4.5, 0.0), (-0.75, 4.32, 0.0), 0.02, al, 8))
    parts.append(L.curve_tube("Conduit", [(0.05, 0.3, 0.33), (0.06, 6.0, 0.35), (0.05, top - 0.6, 0.3)], 0.015, dark, verts=8))
    # Life support at the foot: two oxygen racks, a regulator box and a hose reel.
    rack_x = 1.25
    for i, z in enumerate((-0.25, 0.25)):
        parts.append(L.cylinder(f"Tank{i}", (rack_x, 0.65, z), "y", 0.17, 1.1, tank, 24, 0.02))
        parts.append(L.sphere(f"TankTop{i}", (rack_x, 1.2, z), 0.17, tank, scale=(1, 0.5, 1), segs=24, rings=8))
        parts.append(L.cylinder(f"Valve{i}", (rack_x, 1.32, z), "y", 0.03, 0.08, white, 12, 0.004))
    # Reaches 0.4 m below the ground point, like the footing, so it never floats on a slope.
    parts.append(L.box("RackBase", (rack_x, -0.1, 0), (0.5, 0.6, 1.0), al, 0.01, 2))
    for y in (0.5, 1.0):
        parts.append(L.box(f"Strap{y}", (rack_x, y, 0), (0.37, 0.04, 0.9), dark, 0.004, 1))
    parts.append(L.box("Regulator", (0.75, 0.8, -0.6), (0.4, 0.5, 0.25), white, 0.02, 2))
    parts.append(L.cylinder("Reel", (0.75, 0.55, 0.7), "z", 0.25, 0.15, dark, 28, 0.01))
    parts.append(L.cylinder("ReelHose", (0.75, 0.55, 0.7), "z", 0.2, 0.12, tank, 28, 0.01))
    parts.append(L.curve_tube("Hose", [(rack_x, 1.32, -0.25), (1.0, 1.35, -0.5), (0.85, 1.0, -0.6)], 0.012, dark, verts=8))
    return parts


@prop("Crate", 1024, ao=0.12, view=(1.6, 1.3, 2.0), nominal=(1.0, 1.0, 1.0), border=0.1)
def crate():
    """A painted cargo case with aluminium edge extrusions, corner caps, recessed handles and
    two ratchet straps. Sliced: edges and corners keep their size at any crate size."""
    paint = L.painted("CratePaint", (0.75, 0.22, 0.035), 0.5, 0.35, 1.5)
    al = frame_metal()
    strap = L.fabric("Strap", (0.12, 0.12, 0.13), 220.0, 0.75, 0.3)
    buckle = L.metal("Ratchet", (0.55, 0.55, 0.57), 0.3, "x", 0.1)
    dark = dark_anodised()
    parts = [L.box("Body", (0, 0, 0), (0.97, 0.97, 0.97), paint, 0.01, 2)]
    e = L.box("EdgeX", (0, 0.48, 0.48), (0.92, 0.04, 0.04), al, 0.006, 2)
    for k in range(4):
        parts.append(e if k == 0 else L.duplicate(e, Matrix.Rotation(k * math.pi / 2, 4, "X")))
    e = L.box("EdgeY", (0.48, 0, 0.48), (0.04, 0.92, 0.04), al, 0.006, 2)
    for k in range(4):
        parts.append(e if k == 0 else L.duplicate(e, Matrix.Rotation(k * math.pi / 2, 4, "Z")))
    e = L.box("EdgeZ", (0.48, 0.48, 0), (0.04, 0.04, 0.92), al, 0.006, 2)
    for k in range(4):
        parts.append(e if k == 0 else L.duplicate(e, Matrix.Rotation(k * math.pi / 2, 4, "Y")))
    c = L.box("Corner", (0.47, 0.47, 0.47), (0.08, 0.08, 0.08), dark, 0.015, 3)
    parts.append(c)
    for sx in (1, -1):
        for sy in (1, -1):
            for sz in (1, -1):
                if sx == sy == sz == 1:
                    continue
                o = L.duplicate(c, Matrix.Diagonal((sx, sz, sy, 1)))
                if sx * sy * sz < 0:
                    o.data.flip_normals()
                parts.append(o)
    # Two straps round the case across x, each with a ratchet on top.
    for sx in (-1, 1):
        x = sx * 0.25
        pts = [(x, 0.492, 0.492 - 0.03), (x, 0.492, -0.492 + 0.03), (x, 0.492 - 0.03, -0.492),
               (x, -0.492 + 0.03, -0.492), (x, -0.492, -0.492 + 0.03), (x, -0.492, 0.492 - 0.03),
               (x, -0.492 + 0.03, 0.492), (x, 0.492 - 0.03, 0.492)]
        st = L.curve_tube(f"Strap{sx}", pts, 0.004, strap, cyclic=True, verts=4, resolution=4, poly=True)
        st.data.transform(Matrix.Translation(L.U(x, 0, 0)) @ Matrix.Diagonal((12.0, 1.0, 1.0, 1.0))
                          @ Matrix.Translation(L.U(-x, 0, 0)))
        parts.append(st)
        parts.append(L.box(f"Ratchet{sx}", (x, 0.505, 0.15), (0.06, 0.02, 0.09), buckle, 0.004, 2))
    for sx in (-1, 1):
        parts.append(L.box(f"Handle{sx}", (sx * 0.49, 0.2, 0), (0.02, 0.05, 0.22), dark, 0.008, 2))
    return parts


# ---------------------------------------------------------------- sites

def open_box(name, centre, size, mat, bev=0.02, segs=2):
    """A box without its bottom face, for pieces sunk into the ground: no texture is spent on
    a face nobody sees."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.normal.z < -0.5], context="FACES")
    s = L.US(size)
    for v in bm.verts:
        v.co = Vector((v.co.x * s.x, v.co.y * s.y, v.co.z * s.z))
    obj = L.mesh_object(name, bm, mat, L.place(centre))
    return L.bevel(obj, min(bev, 0.45 * min(size)), segs)


def band(m, v, lo, hi, edge=0.01):
    """1 where lo < v < hi, with soft edges edge wide."""
    a = m.ramp(v, 0.0, 1.0, lo - edge, lo)
    b = m.ramp(v, 1.0, 0.0, hi, hi + edge)
    return m.math("MULTIPLY", a, b)


def stripes(name, a, b, period, coord_axis=2, rough=0.4, wear=0.25, offset=0.0):
    """Paint in alternating bands along a Blender axis (2 = Unity up), period m per pair."""
    m = L.Mat(name)
    c = m.xyz()[coord_axis]
    f = m.math("FRACT", m.math("MULTIPLY", m.math("ADD", c, offset), 1.0 / period))
    t = band(m, f, 0.0, 0.5, 0.004)
    col = m.mix(t, b, a)
    dust = m.ramp(m.noise(5.0, 6, 0.6), 0.0, wear, 0.5, 0.8)
    col = m.mix(dust, col, REGOLITH_DUST)
    m.set(col, 0.0, m.math("ADD", m.math("MULTIPLY", dust, 0.4), rough, clamp=True),
          m.math("MULTIPLY", m.noise(300.0, 2, 0.5), 0.3), 0.15, 0.001)
    return m


SAFETY_ORANGE = (0.78, 0.25, 0.03)
# Sintered regolith and the dust on everything keep close to the ground's own albedo (about
# 0.12 for mare soil, more in the highlands): brighter, a pad outshone the ground threefold.
SINTER = (0.17, 0.163, 0.15)
REGOLITH_DUST = (0.21, 0.2, 0.185)
MARK_YELLOW = (0.72, 0.52, 0.05)


@prop("DepotPad", 2048, ao=0.6, view=(0.55, 0.45, 0.7), sun=(12, 30))
def depot_pad():
    """10 x 1 x 10 m sintered-regolith pad of the supplier's depot, cast in 2.5 m slabs: a
    yellow border and parking box, hazard hatching round the edge, tyre tracks and dust, and
    four low lamp posts at the corners. Origin at its centre; Unity sinks it so its top is
    5 cm above the ground point."""
    m = L.Mat("PadSurface")
    x, y, z = m.xyz()
    ax, ay = m.math("ABSOLUTE", x), m.math("ABSOLUTE", y)
    r = m.math("MAXIMUM", ax, ay)
    top = m.ramp(z, 0.0, 1.0, 0.44, 0.47)
    # Slab joints every 2.5 m, dark and recessed.
    jx = m.ramp(m.math("ABSOLUTE", m.math("SINE", m.math("MULTIPLY", x, math.pi / 2.5))), 1.0, 0.0, 0.0, 0.012)
    jy = m.ramp(m.math("ABSOLUTE", m.math("SINE", m.math("MULTIPLY", y, math.pi / 2.5))), 1.0, 0.0, 0.0, 0.012)
    joint = m.math("MAXIMUM", jx, jy)
    # Paint: a border line, a parking box in the middle, hatching between line and edge.
    line = band(m, r, 4.25, 4.4)
    box_r = m.math("MAXIMUM", m.math("MULTIPLY", ax, 1.0 / 1.6), m.math("MULTIPLY", ay, 1.0 / 2.6))
    park = band(m, box_r, 0.95, 1.0, 0.004)
    hatch_zone = band(m, r, 4.5, 4.85)
    hatch = band(m, m.math("FRACT", m.math("MULTIPLY", m.math("ADD", x, y), 1.6)), 0.0, 0.5, 0.02)
    paint = m.math("MAXIMUM", m.math("MAXIMUM", line, park), m.math("MULTIPLY", hatch_zone, hatch))
    worn = m.ramp(m.noise(6.0, 6, 0.65), 1.0, 0.25, 0.45, 0.7)
    paint = m.math("MULTIPLY", m.math("MULTIPLY", paint, worn), top)
    # Tyre tracks: long streaks across the pad, darker and smoother.
    mp = m.node("ShaderNodeMapping")
    m.link(m.obj, mp.inputs["Vector"])
    mp.inputs["Scale"].default_value = (0.25, 9.0, 1.0)
    tracks = m.math("MULTIPLY", m.ramp(m.noise(1.0, 3, 0.5, coord=mp.outputs["Vector"]), 0.0, 1.0, 0.55, 0.7), top)
    agg = m.noise(60.0, 4, 0.7)
    base = m.mix(m.ramp(agg, 0.0, 1.0, 0.3, 0.7), SINTER, tuple(1.25 * c for c in SINTER))
    dust = m.ramp(m.noise(0.6, 6, 0.6), 0.0, 0.5, 0.45, 0.75)
    col = m.mix(dust, base, REGOLITH_DUST)
    col = m.mix(m.math("MULTIPLY", tracks, 0.5), col, tuple(0.6 * c for c in SINTER))
    col = m.mix(paint, col, MARK_YELLOW)
    col = m.mix(joint, col, tuple(0.4 * c for c in SINTER))
    h = m.math("SUBTRACT", m.math("MULTIPLY", agg, 0.25), m.math("MULTIPLY", joint, 0.8))
    m.set(col, 0.0, m.math("SUBTRACT", 0.92, m.math("MULTIPLY", paint, 0.35)), h, 0.6, 0.004)
    steel = L.painted("LampPaint", (0.24, 0.25, 0.26), 0.5, 0.3)
    lens = L.plain("LampLens", (0.85, 0.82, 0.7), 0.0, 0.15)
    parts = [open_box("Slab", (0, 0, 0), (10.0, 1.0, 10.0), m, 0.04, 2)]
    lamp = [L.cylinder("LampPost", (4.75, 0.85, 4.75), "y", 0.04, 0.7, steel, 12, 0.004),
            L.box("LampHead", (4.75, 1.22, 4.75), (0.18, 0.08, 0.18), steel, 0.01, 2),
            L.box("LampLens", (4.75, 1.175, 4.75), (0.14, 0.012, 0.14), lens, 0.002, 1),
            L.cylinder("LampFoot", (4.75, 0.52, 4.75), "y", 0.09, 0.04, steel, 16, 0.005)]
    parts += lamp
    for k in (1, 2, 3):
        parts += [L.duplicate(o, Matrix.Rotation(k * math.pi / 2, 4, "Z")) for o in lamp]
    return parts


@prop("DepotShed", 2048, ao=0.5, view=(1.3, 0.55, 0.6), sun=(16, 20))
def depot_shed():
    """The depot's 4 x 4 x 6 m prefabricated store: corrugated aluminium walls on a sintered
    plinth, a roller door and a hatch on its +x face, an orange fascia with the depot's name,
    a lamp, a radiator and a cooling unit. Origin at the box's centre; the ground is 1 m below
    it, so 0.3 m of plinth shows."""
    wall = L.Mat("Corrugated")
    x, y, z = wall.xyz()
    corr = wall.math("SINE", wall.math("MULTIPLY", wall.math("ADD", x, y), 2 * math.pi / 0.076))
    dust = wall.math("MAXIMUM", wall.ramp(z, 1.0, 0.0, -1.0, -0.3), wall.ramp(wall.noise(3.0, 6, 0.6), 0.0, 0.25, 0.5, 0.8))
    col = wall.mix(wall.ramp(corr, 0.0, 1.0, -1.0, 1.0), (0.56, 0.56, 0.55), (0.66, 0.66, 0.65))
    col = wall.mix(dust, col, REGOLITH_DUST)
    wall.set(col, wall.ramp(dust, 0.85, 0.2), wall.ramp(dust, 0.38, 0.75), corr, 0.5, 0.008)
    slats = L.Mat("RollerDoor")
    sx, sy, sz = slats.xyz()
    sl = slats.math("SINE", slats.math("MULTIPLY", sz, 2 * math.pi / 0.11))
    sdust = slats.ramp(sz, 1.0, 0.0, -1.0, -0.5)
    scol = slats.mix(sdust, slats.mix(slats.ramp(sl, 0.0, 1.0, -1.0, 1.0), (0.42, 0.43, 0.45), (0.5, 0.51, 0.53)), (0.4, 0.38, 0.35))
    slats.set(scol, 0.0, 0.5, sl, 0.6, 0.006)
    fascia = L.painted("Fascia", SAFETY_ORANGE, 0.5, 0.3)
    # The roof is the shed's brightest face under a high sun: standing seams every 0.75 m and
    # the regolith dust that settles on anything horizontal give it shading and texture.
    roof = L.Mat("ShedRoof")
    rx, ry, rz = roof.xyz()
    seam = band(roof, roof.math("FRACT", roof.math("MULTIPLY", rx, 1.0 / 0.75)), 0.0, 0.035, 0.012)
    rdust = roof.ramp(roof.noise(0.7, 6, 0.65), 0.0, 0.85, 0.38, 0.72)
    streak = roof.ramp(roof.noise(3.0, 4, 0.6), 0.0, 0.35, 0.5, 0.7)
    rcol = roof.mix(roof.math("MAXIMUM", rdust, streak), (0.70, 0.69, 0.66), REGOLITH_DUST)
    rcol = roof.mix(roof.math("MULTIPLY", seam, 0.6), rcol, (0.36, 0.355, 0.34))
    roof.set(rcol, 0.0, roof.ramp(rdust, 0.45, 0.85), roof.math("MULTIPLY", seam, 1.0), 0.6, 0.006)
    white = white_paint()
    al = frame_metal()
    dark = dark_anodised()
    plinth = L.sintered("Plinth", SINTER)
    lens = L.plain("ShedLamp", (0.85, 0.82, 0.7), 0.0, 0.15)
    letters = L.plain("Letters", (0.05, 0.05, 0.055), 0.0, 0.6)
    parts = [open_box("Plinth", (0, -1.35, 0), (4.3, 1.3, 6.3), plinth, 0.04, 2),
             L.box("Walls", (0, 0.05, 0), (4.0, 3.9, 6.0), wall, 0.01, 1),
             L.box("Roof", (0, 2.06, 0), (4.25, 0.12, 6.25), roof, 0.02, 2),
             L.box("Fascia", (0, 1.8, 0), (4.12, 0.42, 6.12), fascia, 0.01, 2)]
    for cx in (-1, 1):
        for cz in (-1, 1):
            parts.append(L.box(f"Post{cx}{cz}", (cx * 1.98, 0.0, cz * 2.98), (0.12, 3.9, 0.12), al, 0.01, 2))
    # Roller door and the hatch beside it, on the +x face.
    parts.append(L.box("DoorFrame", (2.02, 0.32, -0.8), (0.08, 2.1, 3.2), dark, 0.01, 2))
    parts.append(L.box("Door", (2.05, 0.3, -0.8), (0.04, 2.0, 2.9), slats, 0.004, 1))
    parts.append(L.box("DoorBox", (2.12, 1.45, -0.8), (0.2, 0.2, 3.1), al, 0.01, 2))
    parts.append(L.box("HatchFrame", (2.02, 0.27, 1.8), (0.06, 1.98, 1.0), dark, 0.01, 2))
    parts.append(L.box("Hatch", (2.045, 0.25, 1.8), (0.04, 1.86, 0.86), white, 0.008, 2))
    parts.append(L.cylinder("Handle", (2.08, 0.25, 1.5), "y", 0.012, 0.22, al, 8, 0.002))
    parts.append(L.text_mesh("Name", "PARTS DEPOT", (2.065, 1.8, 0.0), 0.26, 0.012, letters, normal="x", up="y"))
    parts.append(L.box("Lamp", (2.14, 1.42, 0.95), (0.12, 0.08, 0.3), dark, 0.01, 2))
    parts.append(L.box("LampLens", (2.14, 1.375, 0.95), (0.1, 0.01, 0.26), lens, 0.002, 1))
    # A radiator panel on the -x wall and a cooling unit at the -z end.
    parts.append(L.box("Radiator", (-2.06, 0.6, 0.0), (0.04, 1.6, 3.0), white, 0.006, 1))
    for k in range(-6, 7):
        parts.append(L.box(f"Fin{k}", (-2.1, 0.6, 0.22 * k), (0.05, 1.5, 0.02), al, 0.003, 1))
    parts.append(L.box("Cooler", (0.4, -0.5, -3.28), (1.2, 0.9, 0.5), white, 0.03, 2))
    parts.append(L.cylinder("Fan", (0.4, -0.45, -3.535), "z", 0.3, 0.02, dark, 24, 0.003))
    parts.append(L.curve_tube("Pipe", [(0.9, -0.2, -3.05), (0.9, 0.5, -3.02), (0.6, 1.2, -3.02)], 0.03, dark, verts=8))
    return parts


@prop("DepotSign", 1024, ao=0.2, view=(1.0, 0.15, 1.3), sun=(16, 25))
def depot_sign():
    """The depot's 8 m sign post: a guyed steel tube on a sintered block, a framed board with
    "SUPPLY DEPOT" on both faces and an amber beacon on top. Origin at the ground point."""
    post = stripes("SignPost", SAFETY_ORANGE, (0.72, 0.71, 0.68), 1.0, rough=0.45)
    block = L.sintered("SignBlock", SINTER)
    board = white_paint()
    frame = dark_anodised()
    letters = L.plain("SignLetters", (0.05, 0.05, 0.055), 0.0, 0.6)
    beacon = L.plain("Beacon", (0.85, 0.45, 0.05), 0.0, 0.15)
    parts = [open_box("Block", (0, -0.15, 0), (0.8, 0.6, 0.8), block, 0.03, 2),
             L.cylinder("Post", (0, 4.0, 0), "y", 0.075, 8.0, post, 20, 0.005),
             L.cylinder("Collar", (0, 0.2, 0), "y", 0.11, 0.08, frame, 20, 0.006),
             L.box("BoardFrame", (0, 7.5, 0), (1.66, 0.86, 0.08), frame, 0.008, 2),
             L.box("Board", (0, 7.5, 0), (1.56, 0.76, 0.09), board, 0.004, 1),
             L.cylinder("BeaconBase", (0, 8.03, 0), "y", 0.09, 0.06, frame, 16, 0.005),
             L.sphere("Beacon", (0, 8.12, 0), 0.08, beacon, segs=16, rings=10)]
    for normal, sz in (("z", 1), ("-z", -1)):
        parts.append(L.text_mesh(f"Supply{sz}", "SUPPLY", (0, 7.66, sz * 0.048), 0.22, 0.008, letters, normal=normal))
        parts.append(L.text_mesh(f"Depot{sz}", "DEPOT", (0, 7.36, sz * 0.048), 0.22, 0.008, letters, normal=normal))
    # Three guy wires to small anchors.
    for k in range(3):
        a = 2 * math.pi * k / 3 + 0.3
        parts.append(L.rod(f"Guy{k}", (0, 5.0, 0), (2.2 * math.cos(a), 0.02, 2.2 * math.sin(a)), 0.006, frame, 6))
        parts.append(L.box(f"Anchor{k}", (2.2 * math.cos(a), 0.0, 2.2 * math.sin(a)), (0.16, 0.12, 0.16), block, 0.01, 1))
    return parts


@prop("ZonePost", 512, ao=0.1, view=(1.0, 0.4, 1.3))
def zone_post():
    """A 1.2 m delivery zone marker: an orange and white banded pole with a reflective cap
    in a weighted foot. Origin at the ground point."""
    pole = stripes("ZonePole", SAFETY_ORANGE, (0.76, 0.75, 0.72), 0.4, rough=0.35, wear=0.3)
    foot = L.painted("ZoneFoot", (0.08, 0.08, 0.085), 0.6, 0.45)
    cap = L.plain("Reflector", (0.85, 0.3, 0.05), 0.2, 0.2)
    return [L.cylinder("Pole", (0, 0.6, 0), "y", 0.04, 1.2, pole, 16, 0.004),
            L.cylinder("Foot", (0, 0.0, 0), "y", 0.2, 0.12, foot, 24, 0.02),
            L.cylinder("FootRing", (0, 0.07, 0), "y", 0.07, 0.03, foot, 16, 0.006),
            L.cylinder("Cap", (0, 1.23, 0), "y", 0.05, 0.06, cap, 16, 0.01)]


@prop("ZoneBeacon", 1024, ao=0.15, view=(1.0, 0.2, 1.3), sun=(16, 25))
def zone_beacon():
    """The zone's 6 m mast to steer by: a banded pole on a ballast foot, an orange marker
    ball with a white belt and an amber lamp. Origin at the ground point."""
    pole = stripes("BeaconPole", SAFETY_ORANGE, (0.76, 0.75, 0.72), 1.0, rough=0.4)
    ball = L.Mat("MarkerBall")
    x, y, z = ball.xyz()
    belt = band(ball, z, 5.93, 6.07, 0.005)
    ball.set(ball.mix(belt, SAFETY_ORANGE, (0.78, 0.77, 0.74)), 0.0, 0.4,
             ball.math("MULTIPLY", ball.noise(200.0, 2, 0.5), 0.2), 0.1, 0.001)
    foot = L.sintered("BeaconFoot", SINTER)
    dark = dark_anodised()
    lamp = L.plain("BeaconLamp", (0.85, 0.45, 0.05), 0.0, 0.15)
    return [open_box("Foot", (0, -0.1, 0), (0.6, 0.4, 0.6), foot, 0.03, 2),
            L.cylinder("Collar", (0, 0.13, 0), "y", 0.12, 0.06, dark, 20, 0.006),
            L.cylinder("Pole", (0, 3.0, 0), "y", 0.075, 6.0, pole, 20, 0.005),
            L.sphere("Ball", (0, 6.0, 0), 0.3, ball, segs=32, rings=18),
            L.cylinder("LampBase", (0, 6.33, 0), "y", 0.06, 0.06, dark, 16, 0.004),
            L.sphere("Lamp", (0, 6.42, 0), 0.06, lamp, segs=16, rings=10)]


@prop("DeliveryPlatform", 1024, ao=0.3, view=(1.2, 0.9, 1.5))
def delivery_platform():
    """The drop platform the cargo ends up on: a 1.4 x 1.2 x 1.4 m steel frame with a grated
    deck, hazard-striped edges and a target ring, on a sintered base. Origin at its centre;
    its lower half is underground,
    so 0.15 m of base shows."""
    grate = L.Mat("Grating")
    x, y, z = grate.xyz()
    gx = grate.ramp(grate.math("ABSOLUTE", grate.math("SINE", grate.math("MULTIPLY", x, math.pi / 0.04))), 1.0, 0.0, 0.0, 0.25)
    gy = grate.ramp(grate.math("ABSOLUTE", grate.math("SINE", grate.math("MULTIPLY", y, math.pi / 0.12))), 1.0, 0.0, 0.0, 0.2)
    bars = grate.math("MAXIMUM", gx, gy)
    rr = grate.math("SQRT", grate.math("ADD", grate.math("MULTIPLY", x, x), grate.math("MULTIPLY", y, y)))
    target = grate.math("MAXIMUM", band(grate, rr, 0.38, 0.43), band(grate, rr, 0.0, 0.06))
    col = grate.mix(bars, (0.05, 0.05, 0.05), (0.42, 0.43, 0.44))
    col = grate.mix(grate.math("MULTIPLY", target, bars), col, MARK_YELLOW)
    grate.set(col, grate.math("MULTIPLY", bars, 0.8), 0.5, bars, 0.8, 0.01)
    edge = stripes("HazardEdge", MARK_YELLOW, (0.04, 0.04, 0.045), 0.2, coord_axis=0, rough=0.5)
    steel = L.painted("PlatformSteel", (0.24, 0.25, 0.26), 0.5, 0.3)
    base = L.sintered("PlatformBase", SINTER)
    parts = [open_box("Base", (0, -0.225, 0), (1.5, 0.75, 1.5), base, 0.03, 2),
             L.box("Deck", (0, 0.57, 0), (1.3, 0.04, 1.3), grate, 0.002, 1)]
    e = L.box("EdgeX", (0, 0.57, 0.67), (1.4, 0.06, 0.06), edge, 0.006, 2)
    parts += [e, L.duplicate(e, Matrix.Rotation(math.pi, 4, "Z"))]
    e = L.box("EdgeZ", (0.67, 0.57, 0), (0.06, 0.06, 1.28), edge, 0.006, 2)
    parts += [e, L.duplicate(e, Matrix.Rotation(math.pi, 4, "Z"))]
    for cx in (-1, 1):
        for cz in (-1, 1):
            parts.append(L.box(f"Leg{cx}{cz}", (cx * 0.66, 0.05, cz * 0.66), (0.08, 1.0, 0.08), steel, 0.006, 2))
            parts.append(L.rod(f"Brace{cx}{cz}", (cx * 0.66, 0.18, cz * 0.62), (cx * 0.66, 0.52, -cz * 0.2), 0.015, steel, 8))
    for cz in (-1, 1):
        parts.append(L.box(f"Rail{cz}", (0, 0.22, cz * 0.66), (1.24, 0.06, 0.05), steel, 0.005, 1))
    return parts


# ---------------------------------------------------------------- main

def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--only", nargs="*", default=None)
    p.add_argument("--out", default="Assets/Graphics/Props")
    p.add_argument("--preview", default=None)
    p.add_argument("--tex-scale", type=float, default=1.0, help="scale every texture size (drafts)")
    p.add_argument("--no-bake", action="store_true", help="geometry and preview only")
    return p.parse_args(argv)


def build(name, spec, args):
    L.reset()
    parts = spec["fn"]()
    obj = L.unwrap_stacked(parts, name)
    # Absolute: Blender saves images with a relative path next to the (unsaved) .blend file.
    out_dir = os.path.abspath(os.path.join(args.out, name))
    size = max(64, int(spec["tex"] * args.tex_scale))
    info = {"name": name, "triangles": L.triangles(obj), "texture": size,
            "size_m": [round(v, 3) for v in (obj.dimensions.x, obj.dimensions.z, obj.dimensions.y)]}
    if not args.no_bake:
        paths, _, stats = L.bake(obj, size, out_dir, name, ao_distance=spec["ao"])
        info.update(stats)
        L.baked_material(obj, paths, name)
    os.makedirs(out_dir, exist_ok=True)
    L.export_fbx(obj, out_dir, name)
    sidecar = os.path.join(out_dir, f"{name}.json")
    if spec["nominal"]:
        # Read by PropAssetPipeline into the library entry: Unity stretches a sliced prop
        # outside its border only.
        with open(sidecar, "w", encoding="utf-8") as f:
            json.dump({"nominal": list(spec["nominal"]), "border": spec["border"]}, f)
    elif os.path.exists(sidecar):
        os.remove(sidecar)
    if args.preview:
        os.makedirs(args.preview, exist_ok=True)
        L.preview(obj, os.path.abspath(os.path.join(args.preview, f"{name}.png")),
                  view=spec["view"], sun=spec["sun"])
    print("PROP", json.dumps(info))
    return info


def main():
    args = parse_args()
    names = args.only or list(PROPS)
    unknown = [n for n in names if n not in PROPS]
    if unknown:
        raise SystemExit(f"unknown props: {unknown}; known: {list(PROPS)}")
    for n in names:
        build(n, PROPS[n], args)


if __name__ == "__main__":
    main()
