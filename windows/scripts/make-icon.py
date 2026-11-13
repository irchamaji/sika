#!/usr/bin/env python3
"""Draws the Windows app icon (src/Sika.App/Assets/Sika.ico): a white music note on a violet→pink rounded square.

Usage: python3 windows/scripts/make-icon.py   (needs Pillow)
"""
from pathlib import Path

from PIL import Image, ImageDraw

S = 1024  # draw large, downscale for each icon size


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def draw() -> Image.Image:
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    grad = Image.new("RGBA", (S, S))
    top, bottom = (91, 63, 214), (231, 72, 140)
    px = grad.load()
    for y in range(S):
        for x in range(S):
            t = (x * 0.35 + y * 0.65) / S
            px[x, y] = (*lerp(top, bottom, t), 255)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=255)
    img.paste(grad, (0, 0), mask)

    d = ImageDraw.Draw(img)
    white = (255, 255, 255, 255)
    # Note head (tilted ellipse approximated by drawing on a rotated layer)
    head = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(head).ellipse((300, 600, 560, 790), fill=white)
    head = head.rotate(20, center=(430, 695), resample=Image.BICUBIC)
    img.alpha_composite(head)
    # Stem
    d.rectangle((510, 250, 570, 690), fill=white)
    # Flag
    d.polygon([(540, 250), (760, 360), (760, 470), (570, 380)], fill=white)
    return img


def main() -> None:
    out = Path(__file__).resolve().parent.parent / "src" / "Sika.App" / "Assets" / "Sika.ico"
    out.parent.mkdir(parents=True, exist_ok=True)
    big = draw()
    big.save(out, format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    big.resize((256, 256), Image.LANCZOS).save(out.with_suffix(".png"))
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
