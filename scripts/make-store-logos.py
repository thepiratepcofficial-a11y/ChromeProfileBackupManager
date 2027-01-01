#!/usr/bin/env python3
"""Generate Microsoft Store logo assets for Profile Backup & Restore Manager.

The shipped icon (assets/app-256.png) is only 256x256, too small for the
310x310 tile at scale-400 (1240px). So this script redraws the same original
shield/profile artwork programmatically at 1024x1024 (two-tone purple rounded
square, shield outline, person silhouette — no Google logos) and renders every
logo size/scale the Store manifest references into store/Assets/.

Run:  python scripts/make-store-logos.py
Needs Pillow (pip install pillow). The GitHub workflow runs this in the build.
"""
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "store" / "Assets"

# Colours sampled from assets/app-256.png
TOP = (103, 58, 222, 255)       # bright purple, upper half
BOTTOM = (38, 27, 84, 255)      # deep purple, lower half
SHIELD_FILL = (24, 18, 52, 255)  # near-black purple inside the shield
SHIELD_LINE = (168, 140, 255, 255)  # light purple shield outline
PERSON = (255, 255, 255, 255)


def draw_icon(size: int) -> Image.Image:
    """Draw the app icon at the requested square size (supersampled x2)."""
    s = size * 2
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    radius = int(s * 0.20)
    # Two-tone rounded square: bright top half, deep bottom half.
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=radius, fill=BOTTOM)
    top = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    td = ImageDraw.Draw(top)
    td.rounded_rectangle([0, 0, s - 1, s - 1], radius=radius, fill=TOP)
    td.rectangle([0, s // 2, s, s], fill=(0, 0, 0, 0))
    # Punch the lower half out of the top layer, then composite.
    mask = Image.new("L", (s, s), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle([0, 0, s - 1, s // 2 + radius], radius=radius, fill=255)
    md.rectangle([0, s // 2, s, s], fill=0)
    img.paste(top, (0, 0), mask)
    d = ImageDraw.Draw(img)

    # Shield: pointed-bottom pentagon centred in the square.
    cx = s / 2
    shield = [
        (cx - 0.21 * s, 0.185 * s),
        (cx, 0.135 * s),
        (cx + 0.21 * s, 0.185 * s),
        (cx + 0.21 * s, 0.52 * s),
        (cx, 0.875 * s),
        (cx - 0.21 * s, 0.52 * s),
    ]
    d.polygon(shield, fill=SHIELD_FILL, outline=SHIELD_LINE, width=max(2, int(s * 0.016)))

    # Person: head circle + shoulders, clipped roughly by the shield sides.
    head_r = 0.105 * s
    head_cy = 0.375 * s
    d.ellipse([cx - head_r, head_cy - head_r, cx + head_r, head_cy + head_r], fill=PERSON)
    sh_w = 0.165 * s
    # Dome (top half of an ellipse) with a flat bottom edge.
    d.pieslice([cx - sh_w, 0.485 * s, cx + sh_w, 0.845 * s],
               start=180, end=360, fill=PERSON)
    return img.resize((size, size), Image.LANCZOS)


def wide_tile(width: int, height: int) -> Image.Image:
    """Wide310x150 tile: icon centred on the deep-purple background."""
    img = Image.new("RGBA", (width, height), BOTTOM)
    icon = draw_icon(height)
    img.alpha_composite(icon, ((width - height) // 2, 0))
    return img


# base name -> (width, height) at scale-100
SQUARE = {
    "StoreLogo": (50, 50),
    "Square44x44Logo": (44, 44),
    "Square150x150Logo": (150, 150),
    "SmallTile": (71, 71),
    "LargeTile": (310, 310),
}
SCALES = (100, 125, 150, 200, 400)
TARGET_SIZES = (16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256)


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    master = draw_icon(1024)
    master.save(ROOT / "assets" / "app-1024.png")

    def save(img: Image.Image, name: str) -> None:
        img.save(OUT / name)

    for base, (w, h) in SQUARE.items():
        for scale in SCALES:
            sw, sh = round(w * scale / 100), round(h * scale / 100)
            icon = master.resize((sw, sh), Image.LANCZOS)
            save(icon, f"{base}.png" if scale == 100 else f"{base}.scale-{scale}.png")
    for scale in SCALES:
        w, h = round(310 * scale / 100), round(150 * scale / 100)
        tile = wide_tile(w, h)
        save(tile, "Wide310x150Logo.png" if scale == 100
             else f"Wide310x150Logo.scale-{scale}.png")
    # Taskbar / Alt-Tab target sizes, plated and unplated variants.
    for ts in TARGET_SIZES:
        icon = master.resize((ts, ts), Image.LANCZOS)
        save(icon, f"Square44x44Logo.targetsize-{ts}.png")
        save(icon, f"Square44x44Logo.targetsize-{ts}_altform-unplated.png")
        save(icon, f"Square44x44Logo.targetsize-{ts}_altform-lightunplated.png")
    # Listing helpers (not in the package): 300x300 store icon, 1080 box art.
    listing = ROOT / "store" / "listing"
    listing.mkdir(parents=True, exist_ok=True)
    master.resize((300, 300), Image.LANCZOS).save(listing / "store-icon-300x300.png")
    master.resize((1080, 1080), Image.LANCZOS).save(listing / "box-art-1080x1080.png")
    print(f"Wrote {len(list(OUT.glob('*.png')))} logo files to {OUT}")


if __name__ == "__main__":
    main()
