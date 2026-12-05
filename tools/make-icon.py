"""Generate app/app.ico for the desktop app shell.

Run once (the produced .ico is committed so builds do not need Python/Pillow):

    python tools/make-icon.py

Design: a rounded teal tile with a small "share" motif (three nodes joined by
links). Drawn on a 1024px canvas and downsampled, so 16/32px stay legible.
"""

import os

from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "app", "app.ico")

SIZES = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (16, 16)]
SS = 1024  # supersampling canvas


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def draw_icon():
    img = Image.new("RGBA", (SS, SS), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # rounded square with a diagonal gradient
    top, bottom = (16, 122, 118), (13, 86, 166)
    radius = int(SS * 0.22)
    grad = Image.new("RGBA", (SS, SS), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grad)
    for y in range(SS):
        gd.line([(0, y), (SS, y)], fill=lerp(top, bottom, y / (SS - 1)) + (255,))
    mask = Image.new("L", (SS, SS), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, SS - 1, SS - 1], radius=radius, fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)

    white = (255, 255, 255, 255)
    soft = (255, 255, 255, 170)

    # three nodes (share graph): top-left, top-right, bottom-centre
    nodes = [(0.30 * SS, 0.34 * SS), (0.70 * SS, 0.34 * SS), (0.50 * SS, 0.68 * SS)]
    r = 0.085 * SS
    # links first (under the nodes)
    d.line([nodes[0], nodes[1]], fill=soft, width=int(0.045 * SS))
    d.line([nodes[0], nodes[2]], fill=soft, width=int(0.045 * SS))
    d.line([nodes[1], nodes[2]], fill=soft, width=int(0.045 * SS))
    for x, y in nodes:
        d.ellipse([x - r, y - r, x + r, y + r], fill=white)

    # a small hint: the top-right node gets a "send" wedge
    ax, ay = nodes[1]
    w = 0.075 * SS
    d.polygon([(ax + r * 0.55, ay - w), (ax + r * 1.55, ay), (ax + r * 0.55, ay + w)], fill=(13, 86, 166, 255))

    return img


def main():
    big = draw_icon()
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    big.save(OUT, format="ICO", sizes=SIZES)
    print("wrote %s (%d bytes)" % (OUT, os.path.getsize(OUT)))


if __name__ == "__main__":
    main()
