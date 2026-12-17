"""Procedural clean-room PBR texture generator (albedo/normal/mask).

Uses only PIL/numpy, seeded per asset name. Textures are 256x256 PNG,
multiples of four as required by the content pipeline. No external inputs.
"""
import hashlib
import json
import os

import numpy as np
from PIL import Image

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TEX = os.path.join(ROOT, "assets", "civis-modern-props", "textures")
MODELS = os.path.join(ROOT, "assets", "civis-modern-props", "models")
NAMES = [
    "civis_mbt", "civis_ifv", "civis_spg", "civis_himars", "civis_sam",
    "civis_mrap", "civis_infantry", "civis_fpv_drone", "civis_helo",
    "civis_jet", "civis_patrol_boat", "civis_guard_tower",
    "civis_perimeter_wall", "civis_border_checkpoint", "civis_radar_dish",
    "civis_bunker", "civis_dragons_teeth",
]


def generate(name):
    seed = int.from_bytes(hashlib.sha256(name.encode("utf-8")).digest()[:8], "big")
    rng = np.random.default_rng(seed)
    n = 256
    yy, xx = np.mgrid[0:n, 0:n].astype(np.float32)

    # Deterministic panel / wear pattern, original to this repository.
    base = np.array([92, 103, 79], dtype=np.float32)
    panel = ((xx // 32 + yy // 32) % 2) * 8.0
    noise = rng.normal(0.0, 6.0, (n, n)).astype(np.float32)
    seam = ((xx % 32 < 2) | (yy % 32 < 2)).astype(np.float32) * -18.0
    r = np.clip(base[0] + panel + noise + seam, 0, 255)
    g = np.clip(base[1] + panel + noise + seam, 0, 255)
    b = np.clip(base[2] + panel * 0.5 + noise + seam, 0, 255)
    albedo = np.dstack([r, g, b]).astype(np.uint8)

    # Height field drives a tangent-space OpenGL normal (green up).
    height = panel + noise * 0.5 + seam
    dx = np.zeros_like(height)
    dy = np.zeros_like(height)
    dx[:, 1:-1] = height[:, 2:] - height[:, :-2]
    dy[1:-1, :] = height[2:, :] - height[:-2, :]
    nx, ny = -dx * 0.05, -dy * 0.05
    nz = np.ones_like(height)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz)
    normal = np.stack([nx * inv, ny * inv, nz * inv], axis=-1)
    normal = np.clip((normal * 0.5 + 0.5) * 255.0, 0, 255).astype(np.uint8)

    mask = np.zeros((n, n, 4), dtype=np.uint8)
    mask[..., 0] = np.clip(150 + noise * 2.0, 0, 255).astype(np.uint8)  # metallic
    mask[..., 1] = np.clip(225 + noise, 0, 255).astype(np.uint8)        # AO
    mask[..., 2] = np.clip(128 + panel, 0, 255).astype(np.uint8)        # detail
    mask[..., 3] = np.clip(180 + noise, 0, 255).astype(np.uint8)        # smoothness

    Image.fromarray(albedo, "RGB").save(os.path.join(TEX, name + "_albedo.png"))
    Image.fromarray(normal, "RGB").save(os.path.join(TEX, name + "_normal.png"))
    Image.fromarray(mask, "RGBA").save(os.path.join(TEX, name + "_mask.png"))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    os.makedirs(TEX, exist_ok=True)
    for name in NAMES:
        generate(name)

    lines = [
        "# LICENSE-EVIDENCE",
        "",
        "All assets listed below were generated from original procedural source code in this repository.",
        "No game files, ripped assets, or third-party models or textures were used.",
        "",
        "- Author: Civis Metropolis Contributors",
        "- License: CC0-1.0 (https://creativecommons.org/publicdomain/zero/1.0/)",
        "- Model provenance: `tools/generate-clean-room-assets/make_models.py`, Blender 5.3 headless,",
        "  primitives only, binary FBX exported with default axis/unit settings (front -Y, up Z).",
        "- Texture provenance: `tools/generate-clean-room-assets/make_textures.py`, Python 3.14 + PIL 13.0.0",
        "  + numpy 2.5.5, deterministic seeded procedural generation.",
        "",
        "| Path | SHA-256 | Author | License | Source |",
        "|---|---|---|---|---|",
    ]
    for name in NAMES:
        for sub, suffix in (("models", ".fbx"), ("textures", "_albedo.png"),
                            ("textures", "_normal.png"), ("textures", "_mask.png")):
            rel = "assets/civis-modern-props/{}/{}{}".format(sub, name, suffix)
            path = os.path.join(ROOT, *rel.split("/"))
            lines.append("| {} | {} | Civis Metropolis Contributors | CC0-1.0 | {} |".format(
                rel, sha256(path),
                "make_models.py" if suffix == ".fbx" else "make_textures.py"))
    with open(os.path.join(ROOT, "LICENSE-EVIDENCE.md"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write("\n".join(lines) + "\n")
    print("Generated", len(NAMES) * 4, "assets and LICENSE-EVIDENCE.md")


if __name__ == "__main__":
    main()
