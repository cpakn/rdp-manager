"""
Builds the RDP Manager icon from assets/art.jpg:
  rounded-square crop of the artwork (kelp + diver, light from above), darkened with a
  vignette, and three glowing monitors standing one behind another -> "many computers".
Small sizes (16-32 px) get a simplified, thicker-stroke variant so they stay readable.

Outputs: app.ico (16..256), assets/icon_preview.png, assets/banner.png (installer header).
Usage:  python tools/make_icon.py
"""
import os
from PIL import Image, ImageDraw, ImageFilter, ImageEnhance, ImageChops

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ART = os.path.join(ROOT, "assets", "art.jpg")
S = 1024  # supersampled canvas

STROKE = (226, 244, 252, 255)
GLOW = (110, 200, 235)
SCREEN_TOP = (36, 86, 104)
SCREEN_BOT = (12, 34, 44)
ACCENT = (214, 42, 64)  # app crimson


def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle((0, 0, size - 1, size - 1), radius=radius, fill=255)
    return m


def art_square(blur=0.0, darken=0.78, crop=None):
    im = Image.open(ART).convert("RGB")
    w, h = im.size
    if crop:
        left, top, side = crop
    else:
        side = min(w, h)
        cx = int(w * 0.56)
        left, top = max(0, min(w - side, cx - side // 2)), 0
    im = im.crop((left, top, left + side, top + side)).resize((S, S), Image.LANCZOS)
    if blur:
        im = im.filter(ImageFilter.GaussianBlur(blur))
    im = ImageEnhance.Brightness(im).enhance(darken)
    im = ImageEnhance.Color(im).enhance(1.15)
    # vignette
    vig = Image.new("L", (S, S), 0)
    ImageDraw.Draw(vig).ellipse((-S * 0.25, -S * 0.30, S * 1.25, S * 1.20), fill=255)
    vig = vig.filter(ImageFilter.GaussianBlur(S * 0.12))
    black = Image.new("RGB", (S, S), (2, 8, 12))
    return Image.composite(im, black, vig)


def gradient(size, top, bot):
    w, h = size
    g = Image.new("RGB", (1, h))
    for y in range(h):
        t = y / max(1, h - 1)
        g.putpixel((0, y), tuple(int(top[i] + (bot[i] - top[i]) * t) for i in range(3)))
    return g.resize((w, h))


def draw_monitor(base, box, stroke_w, alpha=255, stand=True, led=False):
    """Monitor outline with a softly lit screen, optional stand and crimson status LED."""
    x0, y0, x1, y1 = box
    r = int(stroke_w * 1.1)
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)

    # screen fill (opaque enough to hide monitors behind it)
    scr = gradient((x1 - x0, y1 - y0), SCREEN_TOP, SCREEN_BOT).convert("RGBA")
    m = Image.new("L", scr.size, 0)
    ImageDraw.Draw(m).rounded_rectangle((0, 0, scr.size[0] - 1, scr.size[1] - 1), radius=r, fill=int(235 * alpha / 255))
    layer.paste(scr, (x0, y0), m)

    # soft highlight on the upper part of the screen (light from above, like the art)
    hl = Image.new("L", (S, S), 0)
    ImageDraw.Draw(hl).ellipse((x0 - (x1 - x0) * 0.1, y0 - (y1 - y0) * 0.9, x1 + (x1 - x0) * 0.1, y0 + (y1 - y0) * 0.55),
                               fill=int(70 * alpha / 255))
    hl = hl.filter(ImageFilter.GaussianBlur(stroke_w * 1.5))
    clip = Image.new("L", (S, S), 0)
    ImageDraw.Draw(clip).rounded_rectangle(box, radius=r, fill=255)
    hl = ImageChops.multiply(hl, clip)
    layer = Image.alpha_composite(layer, Image.merge("RGBA", (Image.new("L", (S, S), 200),
                                                               Image.new("L", (S, S), 235),
                                                               Image.new("L", (S, S), 250), hl)))
    d = ImageDraw.Draw(layer)

    col = STROKE[:3] + (alpha,)
    d.rounded_rectangle(box, radius=r, outline=col, width=stroke_w)
    if stand:
        cx = (x0 + x1) // 2
        nw = int((x1 - x0) * 0.12)
        d.rectangle((cx - nw // 2, y1, cx + nw // 2, y1 + int(stroke_w * 2.2)), fill=col)
        bw = int((x1 - x0) * 0.42)
        by = y1 + int(stroke_w * 2.2)
        d.rounded_rectangle((cx - bw // 2, by, cx + bw // 2, by + stroke_w), radius=stroke_w // 2, fill=col)
    if led:
        lr = int(stroke_w * 0.75)
        lx, ly = x1 - stroke_w * 2.6, y1 - stroke_w * 2.6
        d.ellipse((lx - lr, ly - lr, lx + lr, ly + lr), fill=ACCENT + (255,))

    # glow behind the outline
    glow = layer.split()[3].filter(ImageFilter.GaussianBlur(stroke_w * 1.2))
    glow = glow.point(lambda v: int(v * 0.55))
    glow_rgb = Image.new("RGBA", (S, S), GLOW + (0,))
    glow_rgb.putalpha(glow)
    base.alpha_composite(glow_rgb)
    base.alpha_composite(layer)


VARIANT = os.environ.get("ICON_VARIANT", "B")


def compose(small=False):
    radius = int(S * 0.20)
    sw = 64 if small else 30
    if small:
        bg = art_square(blur=S * 0.02, darken=0.62).convert("RGBA")
    elif VARIANT == "B":
        # tighter crop so the diver floats free on the right, light glow upper-left
        bg = art_square(darken=0.82, crop=(360, 220, 820)).convert("RGBA")
    else:
        bg = art_square(darken=0.80).convert("RGBA")
    canvas = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    canvas.paste(bg, (0, 0), rounded_mask(S, radius))

    if small:
        # two monitors only, bigger, so it still reads as "several screens" at 16 px
        draw_monitor(canvas, (120, 170, 620, 520), sw, alpha=200, stand=False)
        draw_monitor(canvas, (330, 360, 904, 760), sw, stand=True, led=False)
    elif VARIANT == "B":
        # monitors grouped lower-left, leaving the diver (≈ x 790-860, y 410-490) visible
        draw_monitor(canvas, (80, 260, 430, 500), sw, alpha=185, stand=False)
        draw_monitor(canvas, (300, 170, 650, 410), sw, alpha=185, stand=False)
        draw_monitor(canvas, (130, 420, 650, 770), sw, stand=True, led=True)
    else:
        draw_monitor(canvas, (110, 190, 520, 470), sw, alpha=185, stand=False)
        draw_monitor(canvas, (500, 150, 914, 430), sw, alpha=185, stand=False)
        draw_monitor(canvas, (250, 360, 774, 720), sw, stand=True, led=True)

    # subtle inner border for definition on light taskbars
    edge = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(edge).rounded_rectangle((2, 2, S - 3, S - 3), radius=radius, outline=(150, 210, 230, 70), width=6)
    canvas.alpha_composite(edge)
    return canvas


def main():
    big = compose(small=False)
    small = compose(small=True)
    frames = []
    for size in (256, 128, 64, 48, 40, 32, 24, 20, 16):
        src = small if size <= 32 else big
        frames.append(src.resize((size, size), Image.LANCZOS))

    ico = os.path.join(ROOT, "app.ico")
    frames[0].save(ico, format="ICO", sizes=[(f.width, f.height) for f in frames], append_images=frames[1:])

    # preview sheet
    sheet = Image.new("RGBA", (256 + 40 + 128 + 30 + 64 + 30 + 48 + 30 + 32 + 30 + 16 + 20, 300), (24, 24, 28, 255))
    x = 20
    for f in [frames[0], frames[1], frames[2], frames[3], frames[5], frames[8]]:
        sheet.alpha_composite(f, (x, (300 - f.height) // 2))
        x += f.width + 30
    sheet.save(os.path.join(ROOT, "assets", "icon_preview.png"))

    # installer banner: wide crop of the art, darkened, with the big icon on the left
    im = Image.open(ART).convert("RGB")
    w, h = im.size
    bh = int(w * 170 / 560)
    banner = im.crop((0, int(h * 0.30), w, int(h * 0.30) + bh)).resize((560, 170), Image.LANCZOS)
    banner = ImageEnhance.Brightness(banner).enhance(0.72).convert("RGBA")
    fade = Image.new("L", (560, 170), 0)
    dd = ImageDraw.Draw(fade)
    for y in range(170):
        dd.line((0, y, 560, y), fill=int(150 * (y / 169) ** 1.6))
    banner = Image.composite(Image.new("RGBA", (560, 170), (20, 20, 24, 255)), banner, fade)
    banner.alpha_composite(big.resize((112, 112), Image.LANCZOS), (28, 29))
    banner.convert("RGB").save(os.path.join(ROOT, "assets", "banner.png"))
    print("ok", ico)


if __name__ == "__main__":
    main()
