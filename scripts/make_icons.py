"""Generate the local application icons (no external assets)."""
from __future__ import annotations

import shutil
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[1]


def gradient(size: int, top: tuple[int, int, int], bottom: tuple[int, int, int]) -> Image.Image:
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    px = img.load()
    for y in range(size):
        t = y / max(1, size - 1)
        col = tuple(int(top[i] * (1 - t) + bottom[i] * t) for i in range(3))
        for x in range(size):
            px[x, y] = (*col, 255)
    return img


def rounded_mask(size: int, radius: int) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, size - 1, size - 1), radius=radius, fill=255)
    return mask


def build_icon(char: str, top: tuple[int, int, int], bottom: tuple[int, int, int], output_dir: Path) -> None:
    size = 512
    bg = gradient(size, top, bottom)
    mask = rounded_mask(size, radius=112)
    icon = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    icon.paste(bg, (0, 0), mask)

    # Soft highlight bubble in the top-left.
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ImageDraw.Draw(glow).ellipse((-160, -260, 390, 270), fill=(255, 255, 255, 42))
    glow = glow.filter(ImageFilter.GaussianBlur(34))
    icon = Image.alpha_composite(icon, Image.composite(glow, Image.new("RGBA", (size, size), (0, 0, 0, 0)), mask))

    draw = ImageDraw.Draw(icon)
    # Speech-bubble silhouette with a tail at the bottom-left.
    draw.rounded_rectangle((96, 118, 416, 356), radius=78, fill=(255, 255, 255, 240))
    draw.polygon([(178, 334), (160, 430), (266, 348)], fill=(255, 255, 255, 240))

    font_path = Path(r"C:\Windows\Fonts\msyhbd.ttc")
    try:
        font = ImageFont.truetype(str(font_path), 204)
    except OSError:
        font = ImageFont.truetype(r"C:\Windows\Fonts\segoeuib.ttf", 204)
    box = draw.textbbox((0, 0), char, font=font)
    tw, th = box[2] - box[0], box[3] - box[1]
    draw.text((256 - tw / 2 - box[0], 246 - th / 2 - box[1]), char, font=font, fill=(15, 29, 58, 255))

    # Small sound indicator at the lower-right for "voice".
    draw.ellipse((378, 374, 472, 468), fill=(15, 23, 42, 205))
    for wr, alpha, width in ((17, 255, 12), (31, 225, 11)):
        draw.arc((424 - wr, 421 - wr, 424 + wr, 421 + wr), -48, 48, fill=(125, 243, 255, alpha), width=width)

    output_dir.mkdir(parents=True, exist_ok=True)
    icon.save(output_dir / "app.png")
    icon.save(
        output_dir / "app.ico",
        format="ICO",
        sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
    )


def main() -> int:
    host_assets = ROOT / "src" / "Yuyi.App" / "Assets"
    build_icon("译", (38, 95, 255), (20, 184, 213), host_assets)
    # The built-in voice translation module uses the orange icon within Yuyi's own window.
    with tempfile.TemporaryDirectory() as temp:
        build_icon("音", (249, 115, 22), (225, 29, 72), Path(temp))
        shutil.copyfile(Path(temp) / "app.png", host_assets / "voice-module.png")
    return 0


if __name__ == "__main__":
    sys.exit(main())
