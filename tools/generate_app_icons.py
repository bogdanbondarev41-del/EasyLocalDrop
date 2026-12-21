#!/usr/bin/env python3
"""Build every app-icon asset from the source artwork in the repository root.

The source (icondrop.webp) is an opaque 878x878 RGB image with near-black
corners.  Desktop/legacy icons therefore get an antialiased rounded-square
alpha mask.  Android adaptive layers keep the full artwork inside the visible
72dp circle (safe artwork radius 27.1dp < 33dp) so no OEM mask cuts it.
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_SOURCE = ROOT / "icondrop.webp"

MASTER_SIZE = 1024
ROUNDED_RADIUS_FRACTION = 0.22
ICO_SIZES = (16, 32, 48, 64, 128, 256)
FAVICON_SIZES = (16, 32, 48, 64)
ANDROID_DENSITIES = {
    "mdpi": 1.0,
    "hdpi": 1.5,
    "xhdpi": 2.0,
    "xxhdpi": 3.0,
    "xxxhdpi": 4.0,
}


def rounded_mask(size: int, radius_fraction: float = ROUNDED_RADIUS_FRACTION) -> Image.Image:
    """Supersampled rounded-square mask (white = opaque)."""
    scale = 4
    edge = size * scale
    mask = Image.new("L", (edge, edge), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, edge - 1, edge - 1),
        radius=round(edge * radius_fraction),
        fill=255,
    )
    return mask.resize((size, size), Image.Resampling.LANCZOS)


def circle_mask(size: int) -> Image.Image:
    """Supersampled circular mask for legacy round launcher icons."""
    scale = 4
    edge = size * scale
    mask = Image.new("L", (edge, edge), 0)
    ImageDraw.Draw(mask).ellipse((0, 0, edge - 1, edge - 1), fill=255)
    return mask.resize((size, size), Image.Resampling.LANCZOS)


def rounded_master(rgb: Image.Image) -> Image.Image:
    master = rgb.resize((MASTER_SIZE, MASTER_SIZE), Image.Resampling.LANCZOS).convert("RGBA")
    master.putalpha(rounded_mask(MASTER_SIZE))
    return master


def round_master(rgb: Image.Image) -> Image.Image:
    master = rgb.resize((MASTER_SIZE, MASTER_SIZE), Image.Resampling.LANCZOS).convert("RGBA")
    master.putalpha(circle_mask(MASTER_SIZE))
    return master


def art_silhouette(rgb: Image.Image) -> Image.Image:
    """White antialiased silhouette of the orange artwork (transparent elsewhere)."""
    arr = np.asarray(rgb, dtype=np.float32)
    red_blue = arr[..., 0] - arr[..., 2]
    # Orange is ~#EE9F45 (R-B ~169); dark background is ~#0D0D0D (R-B ~0).
    # The small threshold suppresses WebP ringing in the dark background.
    alpha = np.clip((red_blue - 8.0) / (169.0 - 8.0), 0.0, 1.0)
    alpha8 = np.clip(alpha * 255.0 + 0.5, 0, 255).astype(np.uint8)
    out = np.full((arr.shape[0], arr.shape[1], 4), 255, dtype=np.uint8)
    out[..., 3] = alpha8
    return Image.fromarray(out, "RGBA")


def save_ico(master: Image.Image, path: Path, sizes: tuple[int, ...]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    master.save(path, format="ICO", sizes=[(s, s) for s in sizes])


def save_png(master: Image.Image, path: Path, size: int) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    master.resize((size, size), Image.Resampling.LANCZOS).save(path, format="PNG", optimize=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=DEFAULT_SOURCE)
    parser.add_argument("--root", type=Path, default=ROOT)
    args = parser.parse_args()

    source = args.source.resolve()
    root = args.root.resolve()
    with Image.open(source) as opened:
        if opened.width != opened.height:
            raise SystemExit(f"Source icon must be square, got {opened.size}")
        rgb = opened.convert("RGB")

    rounded = rounded_master(rgb)
    circle = round_master(rgb)
    silhouette = art_silhouette(rgb)

    # Windows executable, title bar and taskbar.
    win_assets = root / "src" / "LocalDrop.App" / "Assets"
    save_ico(rounded, win_assets / "app.ico", ICO_SIZES)
    save_png(rounded, win_assets / "app-icon-preview.png", 256)

    # Web client favicon and in-page brand marks.
    web_assets = root / "src" / "LocalDrop.Core" / "wwwroot" / "assets"
    save_ico(rounded, web_assets / "favicon.ico", FAVICON_SIZES)
    save_png(rounded, web_assets / "app-icon-128.png", 128)

    # Android: density-specific legacy icons, adaptive layers, monochrome mask.
    res = root / "android" / "app" / "src" / "main" / "res"
    for density, scale in ANDROID_DENSITIES.items():
        mipmap = res / f"mipmap-{density}"
        mipmap.mkdir(parents=True, exist_ok=True)

        legacy_px = round(48 * scale)
        rounded.resize((legacy_px, legacy_px), Image.Resampling.LANCZOS).save(
            mipmap / "ic_launcher.png", format="PNG", optimize=True
        )
        circle.resize((legacy_px, legacy_px), Image.Resampling.LANCZOS).save(
            mipmap / "ic_launcher_round.png", format="PNG", optimize=True
        )

        canvas_px = round(108 * scale)
        art_px = round(76 * scale)
        offset = (canvas_px - art_px) // 2

        foreground = Image.new("RGBA", (canvas_px, canvas_px), (0, 0, 0, 0))
        foreground.alpha_composite(
            rgb.resize((art_px, art_px), Image.Resampling.LANCZOS).convert("RGBA"),
            (offset, offset),
        )
        foreground.save(mipmap / "ic_launcher_foreground.png", format="PNG", optimize=True)

        monochrome = Image.new("RGBA", (canvas_px, canvas_px), (0, 0, 0, 0))
        monochrome.alpha_composite(
            silhouette.resize((art_px, art_px), Image.Resampling.LANCZOS),
            (offset, offset),
        )
        monochrome.save(mipmap / "ic_launcher_monochrome.png", format="PNG", optimize=True)

        # White status-bar notification glyph derived from the same artwork.
        drawable = res / f"drawable-{density}"
        drawable.mkdir(parents=True, exist_ok=True)
        notif_px = round(24 * scale)
        silhouette.resize((notif_px, notif_px), Image.Resampling.LANCZOS).save(
            drawable / "ic_notification.png", format="PNG", optimize=True
        )

    # In-app Android BrandMark uses a crisp, pre-rounded PNG.
    brand_dir = res / "drawable-nodpi"
    brand_dir.mkdir(parents=True, exist_ok=True)
    save_png(rounded, brand_dir / "ic_brand_mark.png", 256)

    # Remove the previous placeholder vectors / SVG favicon.
    for old in (
        res / "drawable" / "ic_launcher_foreground.xml",
        res / "drawable" / "ic_launcher_monochrome.xml",
        res / "drawable" / "ic_notification.xml",
        web_assets / "favicon.svg",
    ):
        if old.exists():
            old.unlink()

    print(f"source: {source} ({rgb.width}x{rgb.height}, {source.stat().st_size} bytes)")
    print(f"Windows ICO: {win_assets / 'app.ico'} sizes={ICO_SIZES}")
    print(f"Android densities: {', '.join(ANDROID_DENSITIES)}")
    print(f"Web: {web_assets / 'favicon.ico'}, {web_assets / 'app-icon-128.png'}")


if __name__ == "__main__":
    main()
