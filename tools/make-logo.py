"""Draws the Scanpult logo and writes all app assets (PNG + multi-size ICO).

Usage: python tools/make-logo.py
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ASSETS = Path(__file__).resolve().parent.parent / "src" / "Scanpult" / "Assets"
S = 1024  # master size


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def master(size=S, background=True):
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    u = size / 1024

    if background:
        # rounded square with diagonal gradient: leaf green -> teal
        grad = Image.new("RGBA", (size, size))
        gp = grad.load()
        c1, c2 = (76, 175, 80, 255), (0, 128, 128, 255)  # leaf green -> teal
        for y in range(size):
            for x in range(size):
                gp[x, y] = lerp(c1, c2, (x + y) / (2 * size))
        mask = Image.new("L", (size, size), 0)
        ImageDraw.Draw(mask).rounded_rectangle((0, 0, size - 1, size - 1), radius=int(220 * u), fill=255)
        img.paste(grad, (0, 0), mask)

    # sheet with folded corner
    sheet = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(sheet)
    x0, y0, x1, y1, fold = 270 * u, 170 * u, 754 * u, 854 * u, 130 * u
    d.polygon([(x0, y0), (x1 - fold, y0), (x1, y0 + fold), (x1, y1), (x0, y1)], fill=(255, 255, 255, 255))
    d.polygon([(x1 - fold, y0), (x1 - fold, y0 + fold), (x1, y0 + fold)], fill=(205, 222, 235, 255))
    # text lines
    line = (120, 140, 175, 255)
    for i, w in enumerate((300, 360, 330, 360, 220)):
        ly = 330 * u + i * 90 * u
        d.rounded_rectangle((x0 + 70 * u, ly, x0 + 70 * u + w * u, ly + 34 * u), radius=17 * u, fill=line)
    shadow = sheet.split()[3].filter(ImageFilter.GaussianBlur(18 * u))
    sh = Image.new("RGBA", (size, size), (10, 20, 60, 0))
    sh.putalpha(shadow.point(lambda a: int(a * 0.45)))
    img.alpha_composite(sh, (int(8 * u), int(16 * u)))
    img.alpha_composite(sheet)

    # scan beam: soft glow + bright core
    by = int(560 * u)
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ImageDraw.Draw(glow).rectangle((190 * u, by - 40 * u, 834 * u, by + 40 * u), fill=(255, 196, 60, 150))
    glow = glow.filter(ImageFilter.GaussianBlur(28 * u))
    img.alpha_composite(glow)
    core = ImageDraw.Draw(img)
    core.rounded_rectangle((200 * u, by - 12 * u, 824 * u, by + 12 * u), radius=12 * u, fill=(255, 214, 90, 255))
    core.rounded_rectangle((230 * u, by - 4 * u, 794 * u, by + 4 * u), radius=4 * u, fill=(255, 250, 225, 255))
    return img


def fit(img, w, h, scale=0.8):
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    side = int(min(w, h) * scale)
    icon = img.resize((side, side), Image.LANCZOS)
    canvas.alpha_composite(icon, ((w - side) // 2, (h - side) // 2))
    return canvas


def main():
    m = master()
    m.resize((256, 256), Image.LANCZOS).save(ASSETS / "Logo.png")
    m.resize((512, 512), Image.LANCZOS).save(ASSETS.parent.parent.parent / "notes" / "logo.png")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    m.save(ASSETS / "AppIcon.ico", sizes=[(s, s) for s in sizes])
    # package assets for the packaged dev loop
    m.resize((88, 88), Image.LANCZOS).save(ASSETS / "Square44x44Logo.scale-200.png")
    m.resize((24, 24), Image.LANCZOS).save(ASSETS / "Square44x44Logo.targetsize-24_altform-unplated.png")
    m.resize((48, 48), Image.LANCZOS).save(ASSETS / "Square44x44Logo.targetsize-48_altform-lightunplated.png")
    m.resize((300, 300), Image.LANCZOS).save(ASSETS / "Square150x150Logo.scale-200.png")
    m.resize((50, 50), Image.LANCZOS).save(ASSETS / "StoreLogo.png")
    m.resize((48, 48), Image.LANCZOS).save(ASSETS / "LockScreenLogo.scale-200.png")
    fit(m, 620, 300, 0.85).save(ASSETS / "Wide310x150Logo.scale-200.png")
    fit(m, 1240, 600, 0.6).save(ASSETS / "SplashScreen.scale-200.png")
    print("assets written to", ASSETS)


if __name__ == "__main__":
    main()
