"""Generate the QuickWheel app icon (rounded navy tile + warm segmented ring).

Usage:
    python tools/generate_icon.py

The source art is drawn at 1024px and downsampled, so the small tray sizes stay legible.
Pillow is the only dependency.
"""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter


ROOT = Path(__file__).resolve().parents[1]
ICO_PATH = ROOT / "src" / "QuickWheel" / "Assets" / "QuickWheel.ico"
PNG_PATH = ROOT / "docs" / "images" / "app-icon.png"
SIZE = 1024


def lerp(a: tuple[int, int, int], b: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def make_background() -> Image.Image:
    image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    pixels = image.load()
    inset, radius = 46, 218
    top, bottom = (33, 47, 67), (9, 14, 23)
    for y in range(SIZE):
        for x in range(SIZE):
            # Rounded-rectangle signed distance.
            cx = min(max(x, inset + radius), SIZE - inset - radius)
            cy = min(max(y, inset + radius), SIZE - inset - radius)
            distance = math.hypot(x - cx, y - cy)
            if distance <= radius:
                edge = radius - distance
                t = y / (SIZE - 1)
                r, g, b = lerp(top, bottom, t)
                # soft top-left sheen
                sheen = max(0.0, 1.0 - math.hypot(x - 300, y - 170) / 520)
                r = min(255, round(r + 28 * sheen))
                g = min(255, round(g + 34 * sheen))
                b = min(255, round(b + 43 * sheen))
                alpha = 255 if edge > 2 else round(255 * max(0.0, min(1.0, edge / 2)))
                pixels[x, y] = (r, g, b, alpha)
    return image


def warm_color(angle: float) -> tuple[int, int, int]:
    """angle: screen degrees, 0=right, 90=down."""
    phase = (angle % 360.0) / 360.0
    # gold (top-left) -> orange (right) -> coral (bottom) -> amber (left)
    stops = [
        (0.00, (255, 142, 42)),
        (0.25, (255, 181, 62)),
        (0.50, (255, 118, 38)),
        (0.75, (255, 77, 55)),
        (1.00, (255, 142, 42)),
    ]
    for i in range(len(stops) - 1):
        p0, c0 = stops[i]
        p1, c1 = stops[i + 1]
        if p0 <= phase <= p1:
            local = (phase - p0) / (p1 - p0)
            return lerp(c0, c1, local)
    return stops[0][1]


def make_icon() -> Image.Image:
    background = make_background()
    draw = ImageDraw.Draw(background)

    # Tile border
    draw.rounded_rectangle(
        (46, 46, SIZE - 46, SIZE - 46),
        radius=218,
        outline=(76, 96, 124, 190),
        width=12,
    )

    center = SIZE / 2
    outer = 352
    inner = 166
    count = 8
    sweep = 360.0 / count
    gap = 2.1
    ring = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    rd = ImageDraw.Draw(ring)

    # Soft glowing underlay so the ring reads on both light and dark taskbars.
    glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((center - outer - 22, center - outer - 22, center + outer + 22, center + outer + 22), fill=(255, 105, 32, 110))
    gd.ellipse((center - inner + 8, center - inner + 8, center + inner - 8, center + inner - 8), fill=(0, 0, 0, 0))
    glow = glow.filter(ImageFilter.GaussianBlur(34))
    background = Image.alpha_composite(background, glow)
    draw = ImageDraw.Draw(background)

    for i in range(count):
        start = -90 + i * sweep + gap
        end = -90 + (i + 1) * sweep - gap
        bbox = (center - outer, center - outer, center + outer, center + outer)
        rd.pieslice(bbox, start, end, fill=(255, 255, 255, 255))
    # Punch out the middle to turn the disc into a ring.
    rd.ellipse((center - inner, center - inner, center + inner, center + inner), fill=(0, 0, 0, 0))
    alpha_mask = ring.getchannel("A")

    gradient = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gp = gradient.load()
    for y in range(SIZE):
        for x in range(SIZE):
            dx, dy = x - center, y - center
            r = math.hypot(dx, dy)
            if inner - 4 <= r <= outer + 4:
                angle = math.degrees(math.atan2(dy, dx))
                rr, gg, bb = warm_color(angle)
                # Bright edge and slightly deeper inner edge for a beveled feel.
                t = (r - inner) / (outer - inner)
                shade = 0.80 + 0.28 * (1 - abs(t - 0.58) * 1.4)
                shade = max(0.72, min(1.08, shade))
                gp[x, y] = (
                    max(0, min(255, round(rr * shade))),
                    max(0, min(255, round(gg * shade))),
                    max(0, min(255, round(bb * shade))),
                    255,
                )

    ring_layer = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    colored = Image.composite(gradient, ring_layer, alpha_mask)
    background = Image.alpha_composite(background, colored)
    draw = ImageDraw.Draw(background)

    # Thin highlight on outer and inner rim
    draw.ellipse((center - outer, center - outer, center + outer, center + outer), outline=(255, 232, 178, 140), width=8)
    draw.ellipse((center - inner, center - inner, center + inner, center + inner), outline=(255, 218, 160, 95), width=7)

    # Center dial: dark recess + warm core + crisp white dot.
    draw.ellipse((center - 160, center - 160, center + 160, center + 160), fill=(12, 18, 29, 255), outline=(67, 82, 105, 255), width=10)
    draw.ellipse((center - 94, center - 94, center + 94, center + 94), fill=(255, 139, 42, 255))
    draw.ellipse((center - 62, center - 62, center + 62, center + 62), fill=(255, 213, 139, 255))
    draw.ellipse((center - 30, center - 30, center + 30, center + 30), fill=(255, 251, 240, 255))

    # A couple of tiny cardinal notches outside the ring for a dial silhouette.
    for angle in (0, 90, 180, 270):
        rad = math.radians(angle)
        x1, y1 = center + math.cos(rad) * (outer + 20), center + math.sin(rad) * (outer + 20)
        x2, y2 = center + math.cos(rad) * (outer + 58), center + math.sin(rad) * (outer + 58)
        draw.line((x1, y1, x2, y2), fill=(255, 202, 122, 215), width=18)

    return background.resize((256, 256), Image.Resampling.LANCZOS)


def main() -> None:
    ICO_PATH.parent.mkdir(parents=True, exist_ok=True)
    PNG_PATH.parent.mkdir(parents=True, exist_ok=True)
    icon = make_icon()
    icon.save(PNG_PATH)
    icon.save(
        ICO_PATH,
        format="ICO",
        sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (40, 40), (32, 32), (24, 24), (20, 20), (16, 16)],
    )
    print(f"Wrote {ICO_PATH}")
    print(f"Wrote {PNG_PATH}")


if __name__ == "__main__":
    main()
