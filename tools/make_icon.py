"""生成应用图标 Assets/app.ico（多尺寸）。

设计：深蓝渐变圆角方块 + 四角星（与界面里的品牌星一致）。
不依赖任何设计文件，改颜色/改星形直接跑这个脚本重新出图：

    python tools/make_icon.py

输出 1024 母版后按 LANCZOS 缩到 Windows 常用尺寸，避免 16px 边缘发糊。
"""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw

SIZE = 1024
OUT = Path(__file__).resolve().parent.parent / "src" / "DxWorkbench.App" / "Assets" / "app.ico"

TOP = (92, 141, 255)      # #5C8DFF
BOTTOM = (38, 79, 224)    # #264FE0
STAR = (255, 255, 255)


def gradient(size: int) -> Image.Image:
    """对角渐变：左上亮、右下深（和界面里的品牌块一致）。"""
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1))
            px[x, y] = (
                round(TOP[0] + (BOTTOM[0] - TOP[0]) * t),
                round(TOP[1] + (BOTTOM[1] - TOP[1]) * t),
                round(TOP[2] + (BOTTOM[2] - TOP[2]) * t),
            )
    return img


def squircle_mask(size: int, radius_ratio: float = 0.235) -> Image.Image:
    m = Image.new("L", (size * 4, size * 4), 0)
    d = ImageDraw.Draw(m)
    r = int(size * 4 * radius_ratio)
    d.rounded_rectangle((0, 0, size * 4 - 1, size * 4 - 1), radius=r, fill=255)
    return m.resize((size, size), Image.LANCZOS)


def star_mask(size: int, outer_ratio: float = 0.545, inner_ratio: float = 0.145) -> Image.Image:
    """四角星：外角在正上下左右，内角收缩到 45°，边缘自然内凹。"""
    ss = 4
    big = size * ss
    cx = cy = big / 2
    outer = big * outer_ratio / 2
    inner = big * inner_ratio / 2

    pts = []
    for i in range(8):
        ang = math.radians(90 * (i // 2) + (45 if i % 2 else 0))
        r = outer if i % 2 == 0 else inner
        pts.append((cx + r * math.cos(ang), cy - r * math.sin(ang)))

    m = Image.new("L", (big, big), 0)
    ImageDraw.Draw(m).polygon(pts, fill=255)
    return m.resize((size, size), Image.LANCZOS)


def highlight(size: int) -> Image.Image:
    """左上柔光，让扁平渐变看起来有一点材质感。"""
    g = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(g)
    d.ellipse((-size * 0.35, -size * 0.45, size * 0.75, size * 0.55), fill=42)
    return g.filter(__import__("PIL.ImageFilter", fromlist=["GaussianBlur"]).GaussianBlur(size * 0.09))


def render() -> Image.Image:
    base = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    body = gradient(SIZE).convert("RGBA")
    body.putalpha(squircle_mask(SIZE))

    glow = Image.new("RGBA", (SIZE, SIZE), (255, 255, 255, 0))
    glow.putalpha(highlight(SIZE))
    body = Image.alpha_composite(body, glow)

    star = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    star_layer = Image.new("RGBA", (SIZE, SIZE), STAR + (255,))
    star.paste(star_layer, (0, 0), star_mask(SIZE))
    body = Image.alpha_composite(body, star)

    base.paste(body, (0, 0), body)
    return base


def main() -> None:
    icon = render()
    OUT.parent.mkdir(parents=True, exist_ok=True)
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    icon.save(OUT, format="ICO", sizes=sizes)
    icon.resize((512, 512), Image.LANCZOS).save(OUT.with_suffix(".png"))
    print(f"已生成 {OUT}（{OUT.stat().st_size} 字节，尺寸 {sizes}）")


if __name__ == "__main__":
    main()
