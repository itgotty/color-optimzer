"""Generates the Color Optimizer app icon: a colour ring on a black-blue tile.

Run with the bundled Python:
    python tools/make-icon.py "src/ColorOptimizer/Assets/coloroptimizer.ico"

Pillow renders every size from one 1024 px master, so the 16 px tray icon stays
legible instead of being a blind downscale of a 256 px image.
"""

import colorsys
import sys
from pathlib import Path

from PIL import Image, ImageDraw

MASTER = 1024
TOP = (10, 16, 28)        # near-black blue
BOTTOM = (22, 42, 78)     # deep blue
EDGE = (32, 58, 104)      # subtle rim
WHITE = (255, 255, 255)


def build_mark() -> Image.Image:
    centre = MASTER / 2
    outer = MASTER * 0.37
    inner = MASTER * 0.22

    wheel = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))
    draw = ImageDraw.Draw(wheel)
    box = [centre - outer, centre - outer, centre + outer, centre + outer]

    # One slice per degree, each slightly wider than a degree to avoid seams.
    # Red sits at the top and the hue runs clockwise.
    for degree in range(360):
        r, g, b = colorsys.hsv_to_rgb(degree / 360, 0.82, 1.0)
        colour = (round(r * 255), round(g * 255), round(b * 255), 255)
        draw.pieslice(box, degree - 90, degree - 88.5, fill=colour)

    # Cut the ring and add the dot on a 4x mask for smooth edges.
    scale = 4
    mask = Image.new("L", (MASTER * scale, MASTER * scale), 0)
    cut = ImageDraw.Draw(mask)

    def circle(radius: float, value: int) -> None:
        c = centre * scale
        r = radius * scale
        cut.ellipse([c - r, c - r, c + r, c + r], fill=value)

    circle(outer - 2, 255)
    circle(inner, 0)
    wheel.putalpha(mask.resize((MASTER, MASTER), Image.LANCZOS))

    dot_mask = Image.new("L", (MASTER * scale, MASTER * scale), 0)
    c = centre * scale
    r = MASTER * 0.105 * scale
    ImageDraw.Draw(dot_mask).ellipse([c - r, c - r, c + r, c + r], fill=255)
    dot = Image.new("RGBA", (MASTER, MASTER), WHITE + (255,))
    dot.putalpha(dot_mask.resize((MASTER, MASTER), Image.LANCZOS))
    wheel.alpha_composite(dot)

    return wheel


def build_master() -> Image.Image:
    image = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))

    # Vertical gradient, drawn line by line with alpha so corners can stay round.
    gradient = Image.new("RGBA", (MASTER, MASTER))
    draw = ImageDraw.Draw(gradient)

    for y in range(MASTER):
        t = y / (MASTER - 1)
        colour = tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3))
        draw.line([(0, y), (MASTER, y)], fill=colour + (255,))

    mask = Image.new("L", (MASTER, MASTER), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [0, 0, MASTER - 1, MASTER - 1], radius=int(MASTER * 0.22), fill=255
    )

    image.paste(gradient, (0, 0), mask)

    # A faint rim keeps the tile from melting into a dark taskbar.
    rim = Image.new("RGBA", (MASTER, MASTER), (0, 0, 0, 0))
    ImageDraw.Draw(rim).rounded_rectangle(
        [1, 1, MASTER - 2, MASTER - 2],
        radius=int(MASTER * 0.22),
        outline=EDGE + (190,),
        width=max(2, MASTER // 128),
    )
    image.alpha_composite(rim)

    # The mark: a full hue ring around a white dot. Bold shapes only, so it still
    # reads at 16 px in the tray.
    image.alpha_composite(build_mark())
    return image


def main() -> int:
    target = Path(sys.argv[1] if len(sys.argv) > 1 else "src/ColorOptimizer/Assets/coloroptimizer.ico")
    target.parent.mkdir(parents=True, exist_ok=True)

    master = build_master()

    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    master.save(target, format="ICO", sizes=sizes)

    # Also keep a PNG next to it for the title bar, which scales better than an ICO.
    png = target.with_suffix(".png")
    master.resize((256, 256), Image.LANCZOS).save(png, format="PNG")

    print(f"wrote {target} ({target.stat().st_size} bytes)")
    print(f"wrote {png} ({png.stat().st_size} bytes)")

    # Report what the 16 px icon actually looks like, so the result is verifiable.
    small = master.resize((16, 16), Image.LANCZOS)
    colours = small.getcolors(16 * 16) or []
    colours.sort(reverse=True)
    print("16px dominant colours:", [(c, rgb[:3]) for c, rgb in colours[:4]])

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
