"""Render the DeepSeek Harness (WSL) application icon.

Takes the 1024x1024 desktop icon shipped with DeepSeek Harness
(resources/icon.png), overlays an orange "WSL" badge in the lower-right
corner, and writes a multi-resolution Windows .ico file.

Requires Pillow (`pip install pillow`).

Usage:
    python scripts/render-icon.py [--source assets/dsh-desktop.png] [--output assets/dsh.ico]
"""

from __future__ import annotations

import argparse
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ICON_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)

# Badge geometry in the 1024x1024 source coordinate space.
BADGE_DIAMETER = 360
BADGE_CENTER = (806, 806)

# Orange/red accent that stands out on the white-and-black DeepSeek icon.
BADGE_TOP = (244, 112, 44)
BADGE_BOTTOM = (214, 68, 22)


def _vertical_gradient(size: tuple[int, int], top: tuple[int, int, int], bottom: tuple[int, int, int]) -> Image.Image:
    width, height = size
    gradient = Image.new("RGBA", size)
    pixels = gradient.load()
    for y in range(height):
        t = y / max(1, height - 1)
        color = tuple(round(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        for x in range(width):
            pixels[x, y] = color  # type: ignore[index]
    return gradient


def _font_path() -> str:
    for candidate in (r"C:\Windows\Fonts\segoeuib.ttf", r"C:\Windows\Fonts\arialbd.ttf"):
        if Path(candidate).exists():
            return candidate
    raise FileNotFoundError("A bold TrueType font is required (Segoe UI Bold or Arial Bold)")


def make_badge(diameter: int) -> tuple[Image.Image, int]:
    """Return an RGBA badge with transparent shadow margins, plus its margin size."""
    scale = 4
    margin = int(diameter * 0.14)
    full = diameter + margin * 2
    canvas_size = full * scale
    image = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    center = canvas_size // 2
    radius = diameter * scale // 2

    # Soft drop shadow so the badge reads as a separate sticker at larger sizes.
    shadow = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).ellipse(
        (
            center - radius,
            center - radius + int(canvas_size * 0.012),
            center + radius,
            center + radius + int(canvas_size * 0.012),
        ),
        fill=(0, 0, 0, 110),
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(int(canvas_size * 0.022)))
    image = Image.alpha_composite(image, shadow)

    # White outer ring.
    ring_width = max(1, int(diameter * scale * 0.055))
    ring = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    ImageDraw.Draw(ring).ellipse(
        (center - radius, center - radius, center + radius, center + radius),
        fill=(255, 255, 255, 255),
    )
    image = Image.alpha_composite(image, ring)

    # Gradient fill inside the ring.
    inner_radius = radius - ring_width
    fill_mask = Image.new("L", (canvas_size, canvas_size), 0)
    ImageDraw.Draw(fill_mask).ellipse(
        (center - inner_radius, center - inner_radius, center + inner_radius, center + inner_radius),
        fill=255,
    )
    image.paste(_vertical_gradient((canvas_size, canvas_size), BADGE_TOP, BADGE_BOTTOM), (0, 0), fill_mask)

    # Subtle highlight just inside the ring.
    highlight = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    ImageDraw.Draw(highlight).ellipse(
        (center - inner_radius, center - inner_radius, center + inner_radius, center + inner_radius),
        outline=(255, 255, 255, 70),
        width=max(1, int(ring_width * 0.35)),
    )
    image = Image.alpha_composite(image, highlight)

    # Bold white WSL lettering, fitted to the inner circle.
    max_text_width = int(diameter * scale * 0.68)
    font_size = int(diameter * scale * 0.45)
    font_path = _font_path()
    while font_size > 8:
        font = ImageFont.truetype(font_path, font_size)
        bbox = font.getbbox("WSL", anchor="mm")
        if bbox[2] - bbox[0] <= max_text_width:
            break
        font_size -= 2
    ImageDraw.Draw(image).text((center, center), "WSL", font=font, fill=(255, 255, 255, 255), anchor="mm")

    return image.resize((full, full), Image.Resampling.LANCZOS), margin


def render_icon(source: Path) -> Image.Image:
    base = Image.open(source).convert("RGBA")
    if base.size != (1024, 1024):
        base = base.resize((1024, 1024), Image.Resampling.LANCZOS)
    badge, _ = make_badge(BADGE_DIAMETER)
    layer = Image.new("RGBA", base.size, (0, 0, 0, 0))
    layer.alpha_composite(badge, (BADGE_CENTER[0] - badge.width // 2, BADGE_CENTER[1] - badge.height // 2))
    return Image.alpha_composite(base, layer)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--source",
        type=Path,
        default=Path(__file__).resolve().parent.parent / "src" / "DshWslTray" / "assets" / "dsh-desktop.png",
        help="1024x1024 PNG icon from the DeepSeek Harness desktop app",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).resolve().parent.parent / "src" / "DshWslTray" / "assets" / "dsh.ico",
        help="destination .ico path",
    )
    args = parser.parse_args()

    icon = render_icon(args.source)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    icon.save(
        args.output,
        format="ICO",
        sizes=[(size, size) for size in ICON_SIZES],
    )
    print(f"Wrote {args.output} with sizes: {', '.join(str(s) for s in ICON_SIZES)}")


if __name__ == "__main__":
    main()
