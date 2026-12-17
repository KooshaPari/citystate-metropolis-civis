import json
import os
import shutil

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "Source")
MODEL_SOURCE = os.path.join(ROOT, "assets", "civis-modern-props", "models")
FORTIFICATIONS = {
    "CivisGuardTower": ("civis_guard_tower", "6"),
    "CivisPerimeterWall": ("civis_perimeter_wall", "4"),
    "CivisBorderCheckpoint": ("civis_border_checkpoint", "6"),
    "CivisRadarDish": ("civis_radar_dish", "6"),
    "CivisBunker": ("civis_bunker", "5"),
    "CivisDragonsTeeth": ("civis_dragons_teeth", "3"),
}

for item, (asset, size) in FORTIFICATIONS.items():
    data = {
        "name": asset,
        "category": "prop",
        "values": [
            {"key": "mesh", "value": asset + ".fbx"},
            {"key": "size", "value": size},
            {"key": "placeable", "value": "true"},
        ],
    }
    with open(os.path.join(OUT, item + ".json"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(json.dumps(data, indent=2) + "\n")
    shutil.copyfile(
        os.path.join(MODEL_SOURCE, asset + ".fbx"),
        os.path.join(OUT, asset + ".fbx"),
    )
print("Wrote", len(FORTIFICATIONS), "prop item files and staged their FBX meshes")
