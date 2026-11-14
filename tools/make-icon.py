"""Generates the Color Optimizer app icon: a white "W" on a black-blue tile.

Run with the bundled Python:
    python tools/make-icon.py "src/ColorOptimizer/Assets/coloroptimizer.ico"

Pillow renders every size from one 1024 px master, so the 16 px tray icon stays
legible instead of being a blind downscale of a 256 px image.
"""

import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

MASTER = 1024
TOP = (10, 16, 28)        # near-black blue
BOTTOM = (22, 42, 78)     # deep blue
EDGE = (32, 58, 104)      # subtle rim
WHITE = (255, 255, 255)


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

    # The W.
    font_path = Path(r"C:\Windows\Fonts\segoeuib.ttf")
    if not font_path.exists():
        font_path = Path(r"C:\Windows\Fonts\arialbd.ttf")

    font = ImageFont.truetype(str(font_path), int(MASTER * 0.62))

    text = "W"
    box = ImageDraw.Draw(image).textbbox((0, 0), text, font=font)
    width = box[2] - box[0]
    height = box[3] - box[1]

    position = (
        (MASTER - width) / 2 - box[0],
        (MASTER - height) / 2 - box[1] - MASTER * 0.015,
    )

    ImageDraw.Draw(image).text(position, text, font=font, fill=WHITE + (255,))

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
