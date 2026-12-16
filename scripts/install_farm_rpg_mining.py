#!/usr/bin/env python3
"""Install Tiny Farm RPG mining and forge props.

Vendor pack → role-based Content paths (no pack name in destinations):
  Decorations/rocks/ore_rocks.png        3 cols (plain, copper, iron) x 2 rows (single, double), 32x16 cells
  Decorations/workbenches/furnace.png    5 frames of 32x32: unlit, then 4 burning frames
  Decorations/workbenches/anvil.png      one 32x26 iron anvil, base 2 px above the bottom like the furnace
"""
from __future__ import annotations

from pathlib import Path

try:
    from PIL import Image
except ImportError as e:
    raise SystemExit("Pillow required: pip install Pillow") from e

REPO = Path(__file__).resolve().parents[1]
PACK = (
    REPO
    / "client/Deathborn.Client/Content/Characters"
    / "Farm RPG - Tiny Asset Pack - (All in One)"
)
CONTENT = REPO / "client/Deathborn.Client/Content"
MGCB = CONTENT / "Content.mgcb"

MINERALS = PACK / "Objects/Exterior/Mine and Dungeon/stone with minerals.png"
FURNACE = PACK / "Objects/Work Benches/Furnace.png"
ANVIL = PACK / "Objects/Work Benches/Anvil.png"

# The boulder block of the minerals sheet starts at y=144 and is a grid of
# 32x16 cells. Rows 0-2 are single boulders, rows 3-5 double boulders.
BOULDER_TOP = 144
BOULDER_W, BOULDER_H = 32, 16
# Sheet column per ore: 0 is the bare rock, 3 has orange (copper) veins, 2 grey (iron).
ORE_COLUMNS = {"plain": 0, "copper": 3, "iron": 2}
SHAPE_ROWS = {"single": 0, "double": 3}

# Anvil sheet: 32x32 cells, one colour per row. Row 1 is the grey iron anvil; its
# base is at y=24 of the cell, so keep the top 26 rows.
ANVIL_CELL = (0, 32, 32, 58)

MGCB_BLOCK = """#begin {mgcb_path}
/importer:TextureImporter
/processor:TextureProcessor
/processorParam:ColorKeyColor=255,0,255,255
/processorParam:ColorKeyEnabled=False
/processorParam:GenerateMipmaps=False
/processorParam:PremultiplyAlpha=True
/processorParam:ResizeToPowerOfTwo=False
/processorParam:MakeSquare=False
/processorParam:TextureFormat=Color
/build:{mgcb_path}

#end {mgcb_path}
"""


def ensure_mgcb(paths: list[Path]) -> None:
    text = MGCB.read_text(encoding="utf-8") if MGCB.is_file() else ""
    blocks: list[str] = []
    for path in paths:
        rel = path.relative_to(CONTENT).as_posix()
        if f"#begin {rel}" in text:
            continue
        blocks.append(MGCB_BLOCK.format(mgcb_path=rel))
    if not blocks:
        print("Content.mgcb already up to date")
        return
    MGCB.write_text(text.rstrip() + "\n\n" + "\n".join(blocks) + "\n", encoding="utf-8")
    print(f"registered {len(blocks)} textures in Content.mgcb")


def ore_rocks() -> Image.Image:
    src = Image.open(MINERALS).convert("RGBA")
    out = Image.new("RGBA", (BOULDER_W * len(ORE_COLUMNS), BOULDER_H * len(SHAPE_ROWS)), (0, 0, 0, 0))
    for oi, col in enumerate(ORE_COLUMNS.values()):
        for si, row in enumerate(SHAPE_ROWS.values()):
            x0 = col * BOULDER_W
            y0 = BOULDER_TOP + row * BOULDER_H
            cell = src.crop((x0, y0, x0 + BOULDER_W, y0 + BOULDER_H))
            out.paste(cell, (oi * BOULDER_W, si * BOULDER_H))
    return out


def main() -> None:
    for path in (MINERALS, FURNACE, ANVIL):
        if not path.is_file():
            raise SystemExit(f"vendor art missing: {path}")

    written: list[Path] = []
    rocks_dir = CONTENT / "Decorations" / "rocks"
    rocks_dir.mkdir(parents=True, exist_ok=True)
    dest = rocks_dir / "ore_rocks.png"
    ore_rocks().save(dest)
    written.append(dest)

    benches = CONTENT / "Decorations" / "workbenches"
    benches.mkdir(parents=True, exist_ok=True)
    dest = benches / "furnace.png"
    Image.open(FURNACE).convert("RGBA").save(dest)
    written.append(dest)
    dest = benches / "anvil.png"
    Image.open(ANVIL).convert("RGBA").crop(ANVIL_CELL).save(dest)
    written.append(dest)

    for path in written:
        print(f"wrote {path.relative_to(CONTENT).as_posix()}")
    ensure_mgcb(written)


if __name__ == "__main__":
    main()
