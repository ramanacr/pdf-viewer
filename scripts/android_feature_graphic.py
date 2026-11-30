#!/usr/bin/env python3
"""Makes the Google Play feature graphic (fastlane/metadata/android/en-US/images/featureGraphic.png).

1024 x 500, 24-bit RGB (Play refuses an alpha channel here): the icon's dark pen colour, the app
icon, the name and two lines, and a phone showing the first store screenshot. Everything in it is
the project's own: assets/app_icon.png and images/phoneScreenshots/01-reading.png (taken by
src/PdfViewer.Android/e2e/store/shots.sh). Run it again when those change:

    python3 scripts/android_feature_graphic.py [--font-regular PATH] [--font-bold PATH]

Fonts: Inter (SIL Open Font License) when installed, else DejaVu Sans; only the rendered pixels go
into the image. Needs Pillow.
"""
import argparse
import os
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
IMAGES = os.path.join(ROOT, "fastlane", "metadata", "android", "en-US", "images")
W, H = 1024, 500
BACKGROUND = (0x1F, 0x23, 0x28)   # the dark colour of the icon's pen
WHITE = (255, 255, 255)
SOFT = (0xF4, 0xC3, 0xCB)         # the icon's light pink
FRAME = (0x0E, 0x10, 0x13)

TITLE = "PDF Viewer"
LINES = ["Read, sign, edit and convert PDFs.", "Offline. No permissions. No tracking."]

FONT_CANDIDATES = {
    "bold": ["/usr/share/fonts/opentype/inter/Inter-SemiBold.otf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
             "C:/Windows/Fonts/seguisb.ttf"],
    "regular": ["/usr/share/fonts/opentype/inter/Inter-Regular.otf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "C:/Windows/Fonts/segoeui.ttf"],
}


def font(path, kind, size):
    for candidate in ([path] if path else []) + FONT_CANDIDATES[kind]:
        if candidate and os.path.exists(candidate):
            return ImageFont.truetype(candidate, size)
    raise SystemExit(f"no {kind} font found: pass --font-{kind}")


def rounded(image, radius):
    mask = Image.new("L", image.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, image.width - 1, image.height - 1), radius, fill=255)
    return mask


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--font-regular")
    parser.add_argument("--font-bold")
    args = parser.parse_args()

    canvas = Image.new("RGB", (W, H), BACKGROUND)
    draw = ImageDraw.Draw(canvas)

    # The phone on the right, running off the bottom edge: the reading screenshot in a dark frame.
    shot = Image.open(os.path.join(IMAGES, "phoneScreenshots", "01-reading.png")).convert("RGB")
    screen_w = 236
    screen = shot.resize((screen_w, round(shot.height * screen_w / shot.width)), Image.LANCZOS)
    bezel = 10
    phone = Image.new("RGB", (screen.width + 2 * bezel, screen.height + 2 * bezel), FRAME)
    phone.paste(screen, (bezel, bezel), rounded(screen, 18))
    px, py = 730, 58
    shadow = Image.new("L", (W, H), 0)
    ImageDraw.Draw(shadow).rounded_rectangle((px + 6, py + 12, px + phone.width + 6, py + phone.height + 12), 30, fill=150)
    canvas.paste((0x0A, 0x0C, 0x0F), (0, 0), shadow.filter(ImageFilter.GaussianBlur(14)))
    canvas.paste(phone, (px, py), rounded(phone, 30))

    # The icon, the name and two lines on the left.
    icon = Image.open(os.path.join(ROOT, "assets", "app_icon.png")).convert("RGBA").resize((132, 132), Image.LANCZOS)
    canvas.paste(icon, (72, 118), icon)
    draw.text((72, 276), TITLE, font=font(args.font_bold, "bold", 62), fill=WHITE)
    line_font = font(args.font_regular, "regular", 27)
    for i, line in enumerate(LINES):
        draw.text((74, 360 + i * 40), line, font=line_font, fill=SOFT)

    out = os.path.join(IMAGES, "featureGraphic.png")
    canvas.save(out, optimize=True)
    print(out, canvas.size, canvas.mode)


if __name__ == "__main__":
    main()
