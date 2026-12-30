from __future__ import annotations

import json
import struct
from pathlib import Path

from PIL import Image


ROOT = Path(__file__).resolve().parents[1]
VRM = ROOT / "pack" / "Milfy.vrm"
OUT = ROOT / "pack" / "vrm_textures"


def read_glb(path: Path):
    blob = path.read_bytes()
    if blob[:4] != b"glTF":
        raise ValueError("not a GLB")
    json_length = struct.unpack_from("<I", blob, 12)[0]
    json_start = 20
    doc = json.loads(blob[json_start:json_start + json_length].decode("utf-8"))
    bin_start = json_start + json_length + 8
    bin_length = struct.unpack_from("<I", blob, json_start + json_length)[0]
    return doc, blob[bin_start:bin_start + bin_length]


def view_bytes(doc, binary, view_index):
    view = doc["bufferViews"][view_index]
    start = view.get("byteOffset", 0)
    end = start + view["byteLength"]
    return binary[start:end]


def main():
    doc, binary = read_glb(VRM)
    OUT.mkdir(exist_ok=True)
    print(f"VRM: {VRM}")
    print(f"nodes={len(doc['nodes'])} meshes={len(doc['meshes'])} materials={len(doc['materials'])} images={len(doc['images'])} skins={len(doc['skins'])}")
    print("materials:")
    for i, material in enumerate(doc["materials"]):
        pbr = material.get("pbrMetallicRoughness", {})
        tex = pbr.get("baseColorTexture", {}).get("index", "none")
        print(f"  {i}: {material.get('name', '')} texture={tex} alpha={material.get('alphaMode', 'OPAQUE')} doubleSided={material.get('doubleSided', False)}")
    print("images:")
    for i, image in enumerate(doc["images"]):
        name = image.get("name", f"image_{i}")
        suffix = ".png" if image.get("mimeType") == "image/png" else ".jpg"
        target = OUT / f"{i:02d}_{name}{suffix}"
        target.write_bytes(view_bytes(doc, binary, image["bufferView"]))
        with Image.open(target) as im:
            print(f"  {target.name}: {im.size} {im.mode}")
    print("mesh bindings:")
    for i, node in enumerate(doc["nodes"]):
        if "mesh" in node:
            print(f"  node {i}: {node.get('name', '')} mesh={node['mesh']} skin={node.get('skin', 'none')}")


if __name__ == "__main__":
    main()
