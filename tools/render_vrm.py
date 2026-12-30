from __future__ import annotations

import json
import math
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter
from numba import njit


ROOT = Path(__file__).resolve().parents[1]
VRM = ROOT / "pack" / "Milfy.vrm"
OUT = ROOT / "pack"
PREVIEW = ROOT / "ref" / "milfy_vrm_preview.png"
SHEET = OUT / "milfy_sheet.png"

SLOT = 384
FRAME_COUNT = 8
SUPERSAMPLE = 2
RENDER_SIZE = SLOT * SUPERSAMPLE
TEX_SIZE = 2048

# Neck joint sits at 79.5% of bind height. Keep the face isotropic.
HERO_HEAD_RATIO = 0.47
CHIBI_ANCHOR = 0.795
BODY_Y_SCALE = 0.55
HEAD_Y_SCALE = HEAD_XZ_SCALE = 1.85
BODY_XZ_SCALE = 0.70


def proportion_height(model_height: float) -> float:
    """Return the warped model height used to fit every frame consistently."""
    return model_height * (
        CHIBI_ANCHOR * BODY_Y_SCALE
        + (1.0 - CHIBI_ANCHOR) * HEAD_Y_SCALE
    )


def apply_hero_proportions(doc, worlds, joint_mats, floor_y):
    # Scale the posed skeleton before blending skin weights. Both transforms
    # agree at the neck and raised sleeves keep their body proportions.
    neck = next(i for i, n in enumerate(doc['nodes']) if n.get('name') == 'Neck')
    anchor = worlds[neck][:3, 3]
    origin = np.array([0., floor_y, 0.])
    body = np.array([BODY_XZ_SCALE, BODY_Y_SCALE, BODY_XZ_SCALE])
    pivot = origin + (anchor - origin) * body
    head = set()
    pending = [neck]
    while pending:
        i = pending.pop()
        head.add(i)
        pending.extend(doc['nodes'][i].get('children', []))
    for mat, joint in zip(joint_mats, doc['skins'][0]['joints']):
        scale = HEAD_Y_SCALE if joint in head else body[:, None]
        mat[:3, 3] -= anchor
        mat[:3] *= scale
        mat[:3, 3] += pivot


def read_glb(path: Path):
    blob = path.read_bytes()
    json_length = struct.unpack_from("<I", blob, 12)[0]
    json_start = 20
    doc = json.loads(blob[json_start:json_start + json_length].decode("utf-8"))
    bin_start = json_start + json_length + 8
    bin_length = struct.unpack_from("<I", blob, json_start + json_length)[0]
    return doc, blob[bin_start:bin_start + bin_length]


COMPONENT_DTYPES = {
    5120: np.int8,
    5121: np.uint8,
    5122: np.int16,
    5123: np.uint16,
    5125: np.uint32,
    5126: np.float32,
}
TYPE_WIDTH = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def accessor(doc, binary, index):
    ac = doc["accessors"][index]
    view = doc["bufferViews"][ac["bufferView"]]
    width = TYPE_WIDTH[ac["type"]]
    dtype = np.dtype(COMPONENT_DTYPES[ac["componentType"]])
    start = view.get("byteOffset", 0) + ac.get("byteOffset", 0)
    stride = view.get("byteStride", dtype.itemsize * width)
    count = ac["count"]
    if stride == dtype.itemsize * width:
        result = np.frombuffer(binary, dtype=dtype, count=count * width, offset=start).reshape(count, width)
    else:
        result = np.empty((count, width), dtype=dtype)
        for row in range(count):
            off = start + row * stride
            result[row] = np.frombuffer(binary, dtype=dtype, count=width, offset=off)
    if ac.get("normalized") and np.issubdtype(dtype, np.integer):
        if np.issubdtype(dtype, np.signedinteger):
            result = np.maximum(result / max(1, np.iinfo(dtype).max), -1.0)
        else:
            result = result / np.iinfo(dtype).max
    return result


def quat_matrix(q):
    x, y, z, w = q
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 0],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 0],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), 0],
        [0, 0, 0, 1],
    ], dtype=np.float64)


def axis_quat(axis: str, angle: float):
    half = angle * 0.5
    s, c = math.sin(half), math.cos(half)
    return {"x": (s, 0, 0, c), "y": (0, s, 0, c), "z": (0, 0, s, c)}[axis]


def node_matrix(node, extra=None):
    if "matrix" in node:
        base = np.array(node["matrix"], dtype=np.float64).reshape((4, 4), order="F")
        return base
    t = np.eye(4, dtype=np.float64)
    tr = node.get("translation", [0, 0, 0])
    t[:3, 3] = tr
    scale = np.diag(list(node.get("scale", [1, 1, 1])) + [1.0]).astype(np.float64)
    rot = quat_matrix(node.get("rotation", [0, 0, 0, 1]))
    if extra is not None:
        rot = rot @ (extra if isinstance(extra, np.ndarray) else quat_matrix(extra))
    return t @ rot @ scale


def build_world_matrices(doc, pose):
    nodes = doc["nodes"]
    parents = [-1] * len(nodes)
    for parent, node in enumerate(nodes):
        for child in node.get("children", []):
            parents[child] = parent
    worlds = [None] * len(nodes)

    def visit(index):
        if worlds[index] is not None:
            return worlds[index]
        local = node_matrix(nodes[index], pose.get(index))
        parent = parents[index]
        worlds[index] = local if parent < 0 else visit(parent) @ local
        return worlds[index]

    for i in range(len(nodes)):
        visit(i)
    return worlds


ACTIONS = dict(pickup=6, carry=6, give=6, hurt=5, attack=8, dodge=6, down=2)


def get_pose(doc, kind, phase=0.0):
    by_name = {node.get("name", ""): i for i, node in enumerate(doc["nodes"])}
    pose = {}

    def add(name, axis, angle):
        if name in by_name:
            rotation = quat_matrix(axis_quat(axis, angle))
            index = by_name[name]
            pose[index] = rotation if index not in pose else pose[index] @ rotation

    if kind == "idle":
        add("Upper_arm.L", "z", 0.92)
        add("Upper_arm.R", "z", -0.92)
        add("Lower_arm.L", "z", 0.14)
        add("Lower_arm.R", "z", -0.14)
        add("Hips", "z", 0.025 * math.sin(phase))
        add("Chest", "z", -0.012 * math.sin(phase))
        add("Head", "z", -0.018 * math.sin(phase))
    elif kind == "walk":
        s = math.sin(phase)
        add("Upper_leg.L", "x", 0.45 * s)
        add("Upper_leg.R", "x", -0.45 * s)
        add("Lower_leg.L", "x", -0.50 * max(0.0, -s))
        add("Lower_leg.R", "x", -0.50 * max(0.0, s))
        add("Upper_arm.L", "z", 0.92)
        add("Upper_arm.R", "z", -0.92)
        add("Upper_arm.L", "x", -0.13 * s)
        add("Upper_arm.R", "x", 0.13 * s)
        add("Lower_arm.L", "z", 0.14)
        add("Lower_arm.R", "z", -0.14)
        add("Lower_arm.L", "x", 0.10 * s)
        add("Lower_arm.R", "x", -0.10 * s)
        add("Hips", "z", 0.055 * s)
        add("Chest", "z", -0.035 * s)
        add("Hips", "y", 0.035 * math.sin(phase + math.pi / 2))
    elif kind == "run":
        s = math.sin(phase)
        add("Upper_leg.L", "x", 0.80 * s)
        add("Upper_leg.R", "x", -0.80 * s)
        add("Lower_leg.L", "x", -0.80 * max(0.0, -s))
        add("Lower_leg.R", "x", -0.80 * max(0.0, s))
        add("Upper_arm.L", "z", 0.72)
        add("Upper_arm.R", "z", -0.72)
        add("Upper_arm.L", "x", -0.48 * s)
        add("Upper_arm.R", "x", 0.48 * s)
        add("Lower_arm.L", "x", 0.42 * s)
        add("Lower_arm.R", "x", -0.42 * s)
        add("Hips", "z", 0.09 * s)
        add("Chest", "z", -0.08 * s)
        add("Chest", "x", -0.12)
        add("Head", "x", -0.08)
    elif kind == "cast":
        add("Upper_arm.L", "z", -0.60)
        add("Upper_arm.R", "z", 0.60)
        add("Lower_arm.L", "z", -0.18)
        add("Lower_arm.R", "z", 0.18)
        add("Hips", "z", -0.04)
        add("Head", "z", 0.035)
    elif kind in ACTIONS:
        t = phase
        pulse = math.sin(math.pi*t)
        step = math.sin(2*math.pi*t)
        bend, tilt, reach, twist, stride = 0, 0, .9, 0, 0
        if kind == 'pickup':
            bend = math.sin(math.pi*min(1,t*1.15))
            tilt, reach = -.49*bend, .91+.38*bend-.35*t**4
        elif kind == 'carry':
            reach, stride, tilt = .56+.09*step, .65*step, .06*step
        elif kind == 'give':
            reach, tilt, twist = .56+.43*t, -.22*pulse, .26*pulse
        elif kind == 'attack':
            twist, tilt, stride = 1.25*step, .32*step, -.77*pulse
            reach, bend = .85-1.65*pulse, .4*pulse
        elif kind == 'hurt':
            tilt, reach, bend = .49*math.sin(5*t)*(1-t), .94-1.35*pulse, .7*pulse
        elif kind == 'dodge':
            tilt, bend, stride, reach = -1.1*pulse, pulse, step, .9-1.1*pulse
        else:
            tilt, bend, reach = 1.52, .46+.14*t, .55
        add("Hips","z",tilt)
        add("Chest","y",twist)
        add("Chest","x",-.58*bend)
        add("Head","z",-.19*tilt)
        for side,d in [('L',1),('R',-1)]:
            add('Upper_leg.'+side,'x',.81*bend+d*stride)
            add('Lower_leg.'+side,'x',-1.39*bend-.62*max(0,-d*stride))
            add('Upper_arm.'+side,'z',d*reach if kind!='attack' or d==1 else -.9+.5*step)
            forward = 1.23*pulse if kind=='attack' else .04
            if kind=='carry': forward = 1.14
            if kind=='give': forward = 1.14+.38*pulse-1.07*t**5
            if kind=='pickup': forward = 1.14*min(1,2.6*t)-.57*bend
            add('Upper_arm.'+side,'y',-d*forward)
            add('Lower_arm.'+side,'z',-d*(.26+.46*bend))
    return pose


def load_textures(doc):
    images = []
    tex_dir = ROOT / "pack" / "vrm_textures"
    tex_dir.mkdir(exist_ok=True)
    for i, image in enumerate(doc["images"][:4]):
        name = image.get("name", f"image_{i}")
        path = tex_dir / f"{i:02d}_{name}.png"
        if not path.exists():
            raise FileNotFoundError(f"run inspect_vrm.py first: {path}")
        with Image.open(path) as source:
            rgba = source.convert("RGBA")
            if rgba.size != (TEX_SIZE, TEX_SIZE):
                rgba = rgba.resize((TEX_SIZE, TEX_SIZE), Image.Resampling.LANCZOS)
            images.append(np.asarray(rgba, dtype=np.uint8).copy())
    return np.stack(images, axis=0)


def prepare_model(doc, binary):
    inverse = accessor(doc, binary, doc["skins"][0]["inverseBindMatrices"]).astype(np.float64)
    inverse = inverse.reshape((-1, 4, 4)).transpose(0, 2, 1)
    joint_indices = np.asarray(doc["skins"][0]["joints"], dtype=np.int32)
    primitives = []
    for node_index, node in enumerate(doc["nodes"]):
        if "mesh" not in node:
            continue
        mesh = doc["meshes"][node["mesh"]]
        skin = doc["skins"][node.get("skin", 0)]
        joints = np.asarray(skin["joints"], dtype=np.int32)
        for primitive in mesh["primitives"]:
            attrs = primitive["attributes"]
            pos = accessor(doc, binary, attrs["POSITION"]).astype(np.float64)
            # Tuck the long tails behind the ears, shortening their free ends
            # in bind space so they clear the floor after head enlargement.
            if mesh['name'].startswith('Hair_Twintails'):
                pos[:, 0] = np.sign(pos[:, 0]) * (0.078 + 0.32 * (abs(pos[:, 0]) - 0.092))
                pos[:, 1] = 1.205 + 0.50 * (pos[:, 1] - 1.205)
                pos[:, 2] = 0.052 + 0.45 * (pos[:, 2] - 0.052)
            if mesh['name'].startswith('Hair_Front'):
                pos[:, 1] += 0.023 * np.clip((1.18 - pos[:, 1]) / 0.06, 0, 1)
            uv = accessor(doc, binary, attrs["TEXCOORD_0"]).astype(np.float64) if "TEXCOORD_0" in attrs else np.zeros((len(pos), 2))
            if "JOINTS_0" in attrs and "WEIGHTS_0" in attrs:
                joints_local = accessor(doc, binary, attrs["JOINTS_0"]).astype(np.int32)
                weights = accessor(doc, binary, attrs["WEIGHTS_0"]).astype(np.float64)
            else:
                joints_local = np.zeros((len(pos), 4), dtype=np.int32)
                weights = np.zeros((len(pos), 4), dtype=np.float64)
                weights[:, 0] = 1.0
            indices = accessor(doc, binary, primitive["indices"]).reshape(-1).astype(np.int32)
            material = int(primitive.get("material", 0))
            primitives.append((pos, uv, joints_local, weights, indices, joints, material))
    return inverse, joint_indices, primitives


def skin_triangles(doc, binary, model, pose, floor_y=None):
    inverse, _, primitives = model
    worlds = build_world_matrices(doc, pose)
    joint_mats = np.stack([worlds[index] @ inverse[i] for i, index in enumerate(doc["skins"][0]["joints"])], axis=0)
    if floor_y is not None:
        apply_hero_proportions(doc, worlds, joint_mats, floor_y)
    tri_pos, tri_uv, tri_mat = [], [], []
    all_pos = []
    for pos, uv, joints_local, weights, indices, joints, material in primitives:
        mats = joint_mats[joints_local]
        homogeneous = np.concatenate([pos, np.ones((len(pos), 1))], axis=1)
        skinned = np.sum(weights[:, :, None] * np.einsum("vjik,vk->vji", mats, homogeneous), axis=1)[:, :3]
        all_pos.append(skinned)
        tri_pos.append(skinned[indices].reshape(-1, 3, 3))
        tri_uv.append(uv[indices].reshape(-1, 3, 2))
        tri_mat.append(np.full(len(indices) // 3, material, dtype=np.int32))
    return np.concatenate(tri_pos), np.concatenate(tri_uv), np.concatenate(tri_mat), np.concatenate(all_pos)


@njit(cache=True, fastmath=True)
def rasterize(tri_pos, tri_uv, tri_mat, textures, out, depth, sin_a, cos_a, scale, floor_y, center_x, light_x, light_y, light_z):
    height, width = out.shape[0], out.shape[1]
    for ti in range(tri_pos.shape[0]):
        p0 = tri_pos[ti, 0]
        p1 = tri_pos[ti, 1]
        p2 = tri_pos[ti, 2]
        sx0 = width * 0.5 + (p0[0] * cos_a - p0[2] * sin_a - center_x) * scale
        sx1 = width * 0.5 + (p1[0] * cos_a - p1[2] * sin_a - center_x) * scale
        sx2 = width * 0.5 + (p2[0] * cos_a - p2[2] * sin_a - center_x) * scale
        sy0 = height - height / 36.0 - (p0[1] - floor_y) * scale
        sy1 = height - height / 36.0 - (p1[1] - floor_y) * scale
        sy2 = height - height / 36.0 - (p2[1] - floor_y) * scale
        area = (sx1 - sx0) * (sy2 - sy0) - (sx2 - sx0) * (sy1 - sy0)
        if abs(area) < 0.018:
            continue
        min_x = max(0, int(math.floor(min(sx0, sx1, sx2))))
        max_x = min(width - 1, int(math.ceil(max(sx0, sx1, sx2))))
        min_y = max(0, int(math.floor(min(sy0, sy1, sy2))))
        max_y = min(height - 1, int(math.ceil(max(sy0, sy1, sy2))))
        if min_x > max_x or min_y > max_y:
            continue
        # Face normal is also a cheap cel-shading signal.  The VRM is unlit,
        # so keep the model texture dominant and only add a restrained tone.
        e1x, e1y, e1z = p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2]
        e2x, e2y, e2z = p2[0] - p0[0], p2[1] - p0[1], p2[2] - p0[2]
        nx = e1y * e2z - e1z * e2y
        ny = e1z * e2x - e1x * e2z
        nz = e1x * e2y - e1y * e2x
        nl = math.sqrt(nx * nx + ny * ny + nz * nz) + 1e-8
        ndl = abs((nx * light_x + ny * light_y + nz * light_z) / nl)
        shade = 0.80 if ndl < 0.25 else (0.92 if ndl < 0.58 else 1.0)
        inv_area = 1.0 / area
        for py in range(min_y, max_y + 1):
            cy = py + 0.5
            for px in range(min_x, max_x + 1):
                cx = px + 0.5
                w0 = ((sx1 - cx) * (sy2 - cy) - (sy1 - cy) * (sx2 - cx)) * inv_area
                w1 = ((sx2 - cx) * (sy0 - cy) - (sy2 - cy) * (sx0 - cx)) * inv_area
                w2 = 1.0 - w0 - w1
                if w0 < -1e-5 or w1 < -1e-5 or w2 < -1e-5:
                    continue
                z0 = p0[0] * sin_a + p0[2] * cos_a
                z1 = p1[0] * sin_a + p1[2] * cos_a
                z2 = p2[0] * sin_a + p2[2] * cos_a
                z = w0 * z0 + w1 * z1 + w2 * z2
                if z <= depth[py, px]:
                    continue
                uvx = w0 * tri_uv[ti, 0, 0] + w1 * tri_uv[ti, 1, 0] + w2 * tri_uv[ti, 2, 0]
                uvy = w0 * tri_uv[ti, 0, 1] + w1 * tri_uv[ti, 1, 1] + w2 * tri_uv[ti, 2, 1]
                uvx = uvx - math.floor(uvx)
                uvy = uvy - math.floor(uvy)
                tx = uvx * (TEX_SIZE - 1)
                # glTF UVs and PNG rows both start at the top.
                ty = uvy * (TEX_SIZE - 1)
                x0, y0 = int(tx), int(ty)
                x1, y1 = min(x0 + 1, TEX_SIZE - 1), min(y0 + 1, TEX_SIZE - 1)
                fx, fy = tx - x0, ty - y0
                mi = tri_mat[ti]
                tex_index = 0 if mi == 0 else (1 if mi == 1 or mi == 2 else (2 if mi == 3 else 3))
                sampled_alpha = ((1 - fx) * (1 - fy) * textures[tex_index, y0, x0, 3]
                                 + fx * (1 - fy) * textures[tex_index, y0, x1, 3]
                                 + (1 - fx) * fy * textures[tex_index, y1, x0, 3]
                                 + fx * fy * textures[tex_index, y1, x1, 3]) / 255.0
                if sampled_alpha < 0.02:
                    continue
                for c in range(4):
                    value = ((1 - fx) * (1 - fy) * textures[tex_index, y0, x0, c]
                             + fx * (1 - fy) * textures[tex_index, y0, x1, c]
                             + (1 - fx) * fy * textures[tex_index, y1, x0, c]
                             + fx * fy * textures[tex_index, y1, x1, c]) * shade
                    if c < 3:
                        value = min(255.0, value)
                        # Keep iris and lash contrast through downsampling.
                        if mi == 1 or mi == 2:
                            value = max(0.0, value - 0.65 * max(0.0, 218.0 - value))
                        src = value
                        if sampled_alpha < 0.99:
                            src = src * sampled_alpha + out[py, px, c] * (1.0 - sampled_alpha)
                        out[py, px, c] = np.uint8(max(0.0, src))
                    else:
                        out[py, px, 3] = np.uint8(min(255.0, max(float(out[py, px, 3]), sampled_alpha * 255.0)))
                depth[py, px] = z


def render_frame(doc, binary, model, textures, kind, phase, scale, floor_y, top_y, center_x, azimuth=0.0):
    tri_pos, tri_uv, tri_mat, _ = skin_triangles(doc, binary, model, get_pose(doc, kind, phase), floor_y)
    if kind in ACTIONS:
        y = tri_pos[...,1]
        y -= y.min()-floor_y
        squash = dict(pickup=.23, hurt=.13, dodge=.17, attack=.07).get(kind,0)
        y[:] = floor_y+(y-floor_y)*(1-squash*math.sin(math.pi*phase))
        if kind == 'carry':
            y += .032*abs(math.sin(2*math.pi*phase))
        if kind in ('down','dodge'):
            x = tri_pos[...,0]
            x -= (x.min()+x.max())*.5
            tri_pos[...,2] -= (tri_pos[...,2].min()+tri_pos[...,2].max())*.5
            if kind == 'down':
                scale *= .86
                center_x = -.038
    out = np.zeros((RENDER_SIZE, RENDER_SIZE, 4), dtype=np.uint8)
    depth = np.full((RENDER_SIZE, RENDER_SIZE), -1e9, dtype=np.float32)
    # Camera is slightly off the front axis, matching a top-down/chibi game
    # sprite while retaining the face, twin tails and bear accessories.
    # Milfy's VRM front is the -Z side.  A small azimuth keeps the sprite
    # readable as a 3/4 view while showing the face rather than the hair back.
    angle = math.radians(165.0 + azimuth)
    rasterize(tri_pos, tri_uv, tri_mat, textures, out, depth, math.sin(angle), math.cos(angle), scale, floor_y, center_x, 0.25, 0.75, 0.62)
    image = Image.fromarray(out, "RGBA").resize((SLOT, SLOT), Image.Resampling.LANCZOS)
    # A restrained dark contour makes pale VRM textures read at Cinderia's
    # small sprite size without repainting the actual model.
    alpha = image.getchannel("A")
    expanded = alpha.filter(ImageFilter.MaxFilter(5))
    outline = Image.new("RGBA", image.size, (39, 30, 55, 185))
    outline.putalpha(expanded.point(lambda value: int(value * 0.72)))
    outlined = Image.new("RGBA", image.size, (0, 0, 0, 0))
    outlined.alpha_composite(outline)
    outlined.alpha_composite(image)
    return outlined


def add_preview(sheet):
    preview = Image.new("RGBA", (SLOT * 8, SLOT * 5), (28, 25, 40, 255))
    enlarged = sheet.resize((SLOT * 8, SLOT), Image.Resampling.NEAREST)
    preview.alpha_composite(enlarged)
    draw = ImageDraw.Draw(preview)
    labels = ["idle", "idle", "walk", "walk", "walk", "walk", "cast", "hurt"]
    for i, label in enumerate(labels):
        draw.text((i * SLOT + 3, 3), label, fill=(250, 245, 255, 255))
    preview.save(PREVIEW)


DIRECTIONS = {
    "down": 0.0,
    "downleft": -45.0,
    "left": -90.0,
    "upleft": -135.0,
    "up": 180.0,
    "upright": 135.0,
    "right": 90.0,
    "downright": 45.0,
}


def add_direction_preview(strips):
    """Make a labelled contact sheet for the eight facing directions."""
    preview = Image.new("RGBA", (SLOT * 8, SLOT * 4), (28, 25, 40, 255))
    draw = ImageDraw.Draw(preview)
    for row, kind in enumerate(("walk", "run")):
        for col, direction in enumerate(DIRECTIONS):
            frame = strips[f"{kind}_{direction}"][0]
            x, y = col * SLOT, row * SLOT * 2
            preview.alpha_composite(frame, (x, y))
            draw.text((x + 2, y + 2), direction, fill=(250, 245, 255, 255))
            # Show a second phase beneath the first to make motion/footing
            # and the consistent pivot easy to inspect at a glance.
            preview.alpha_composite(strips[f"{kind}_{direction}"][4], (x, y + SLOT))
    path = ROOT / "ref" / "milfy_directions_preview.png"
    preview.save(path)
    return path


def main():
    doc, binary = read_glb(VRM)
    textures = load_textures(doc)
    model = prepare_model(doc, binary)
    _, _, _, bind_pos = skin_triangles(doc, binary, model, {})
    floor_y = float(bind_pos[:, 1].min())
    top_y = float(bind_pos[:, 1].max())
    # Leave room for the raised hands and hair accessories in cast/hurt.
    warped_height = proportion_height(top_y - floor_y)
    # Keep a few pixels of safety margin for cast/hurt arm poses as well as
    # the foot baseline, so no frame touches a 384x384 slot edge.
    scale = (288 - 28) / warped_height * 0.96 * (RENDER_SIZE / 288.)
    measured_ratio = (1.0 - CHIBI_ANCHOR) * HEAD_Y_SCALE / (warped_height / (top_y - floor_y))
    print(
        f"bind bounds: x={bind_pos[:, 0].min():.3f}..{bind_pos[:, 0].max():.3f} "
        f"y={floor_y:.3f}..{top_y:.3f} scale={scale:.1f} "
        f"hero_head_ratio={measured_ratio:.3f} target={HERO_HEAD_RATIO:.3f}"
    )
    if '--actions' not in sys.argv:
        for direction, azimuth in DIRECTIONS.items():
            strip = Image.new("RGBA", (4 * SLOT, SLOT))
            for i in range(4):
                frame = render_frame(doc, binary, model, textures, "idle", i * math.pi / 2,
                                     scale, floor_y, top_y, -0.035, azimuth)
                strip.alpha_composite(frame, (i * SLOT, 0))
            strip.save(OUT / f"idle_{direction}.png")
            print(f"Rendered idle_{direction}.png")
        if '--idle' in sys.argv:
            return
    for kind,count in ACTIONS.items():
        strip = Image.new("RGBA",(SLOT*count,SLOT))
        for i in range(count):
            t = i / (count if kind=='carry' else count-1)
            yaw = {'pickup': -32*min(1,(1-t)*2.5), 'give': -32*min(1,t*3),
                   'attack': -32}.get(kind,0)
            frame = render_frame(doc,binary,model,textures,kind,t,scale,floor_y,top_y,-.035,yaw)
            if kind=='attack' and 3 <= i <= 5:
                # Follow the striking sleeve through the contact frames.
                trail = Image.new("RGBA",(RENDER_SIZE,RENDER_SIZE))
                draw = ImageDraw.Draw(trail)
                for j in range(40):
                    u = j/39
                    a = -1.65 + .97*(i-3) + 1.5*u
                    x,y = 49+41*math.cos(a), 50+23*math.sin(a)
                    radius = (RENDER_SIZE/96)*(.25+1.5*math.sin(math.pi*u))
                    x,y = x*RENDER_SIZE/96,y*RENDER_SIZE/96
                    draw.ellipse((x-radius,y-radius,x+radius,y+radius),
                                 fill=(255,216+int(38*u),170+int(70*u),int(230*u)))
                frame.alpha_composite(trail.resize(frame.size,Image.Resampling.LANCZOS))
            strip.alpha_composite(frame,(i*SLOT,0))
        strip.save(OUT / f"{kind}.png")
    if '--actions' in sys.argv:
        return
    strips = {}
    for kind, count in [("idle", 4), ("cast", 1), ("hurt", 1)]:
        frames = []
        for i in range(count):
            phase = 2 * math.pi * i / count
            print(f"rendering {kind} {i}")
            frames.append(render_frame(doc, binary, model, textures, kind, phase, scale, floor_y, top_y, -0.035, 0.0))
        strip = Image.new("RGBA", (SLOT * count, SLOT), (0, 0, 0, 0))
        for i, frame in enumerate(frames): strip.alpha_composite(frame, (i * SLOT, 0))
        if kind != "hurt": strip.save(OUT / f"{kind}.png")
        strips[kind] = frames
    # Ignore filter fringes when measuring the front silhouette.
    neck_row = round((RENDER_SIZE - RENDER_SIZE / 36 - CHIBI_ANCHOR * (top_y - floor_y) * BODY_Y_SCALE * scale) / SUPERSAMPLE)
    mask = strips['idle'][0].getchannel('A').point(lambda a: 255 if a >= 128 else 0)
    _, top, _, bottom = mask.getbbox()
    left, y0, right, y1 = mask.crop((0, 0, SLOT, neck_row)).getbbox()
    width, height = right - left, y1 - y0
    print(f'idle head={width}x{height} sprite_height={bottom-top} '
          f'head_ratio={height/(bottom-top):.3f} width/height={width/height:.3f}')
    for kind in ("walk", "run"):
        for direction, azimuth in DIRECTIONS.items():
            frames = []
            for i in range(8):
                phase = 2 * math.pi * i / 8
                print(f"rendering {kind}_{direction} {i} azimuth={azimuth:+.0f}")
                frames.append(render_frame(doc, binary, model, textures, kind, phase, scale, floor_y, top_y, -0.035, azimuth))
            strip = Image.new("RGBA", (SLOT * 8, SLOT), (0, 0, 0, 0))
            for i, frame in enumerate(frames):
                strip.alpha_composite(frame, (i * SLOT, 0))
            strip.save(OUT / f"{kind}_{direction}.png")
            strips[f"{kind}_{direction}"] = frames
        # The legacy names are the front-facing strips expected by 0.8.0.
        strips[kind] = strips[f"{kind}_down"]
        legacy = Image.new("RGBA", (SLOT * 8, SLOT), (0, 0, 0, 0))
        for i, frame in enumerate(strips[kind]): legacy.alpha_composite(frame, (i * SLOT, 0))
        legacy.save(OUT / f"{kind}.png")
    frames = strips["idle"][:2] + strips["walk"][:4] + strips["cast"] + strips["hurt"]
    sheet = Image.new("RGBA", (SLOT * FRAME_COUNT, SLOT), (0, 0, 0, 0))
    for i, frame in enumerate(frames):
        sheet.alpha_composite(frame, (i * SLOT, 0))
    # Write through a sidecar: Windows image viewers may briefly keep the
    # previous atlas open, while the final copy remains an ordinary PNG.
    sidecar = SHEET.with_name("milfy_sheet.rendered.png")
    sheet.save(str(sidecar), format="PNG")
    sidecar.replace(SHEET)
    add_preview(sheet)
    direction_preview = add_direction_preview(strips)
    print(f"saved {SHEET}")
    print(f"saved {PREVIEW}")
    print(f"saved {direction_preview}")


if __name__ == "__main__":
    main()
