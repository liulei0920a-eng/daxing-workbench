"""把 Assets/app.ico 转成 macOS 的 .icns。

为什么要自己拼：macOS 上的常规做法是 `sips` + `iconutil`，但那两步只能在 Mac 上跑。
交叉编译阶段（比如在 Windows 上）也要能产出能用的 .app，所以这里直接按
Apple 的 icns 容器格式写文件——格式很简单：'icns' + 总长 + 若干个 (类型 + 长度 + PNG)。

用法：
    python tools/make_icns.py [源 ico] [目标 icns]
默认：
    src/DxWorkbench.App/Assets/app.ico → src/DxWorkbench.App/Assets/app.icns
"""
from __future__ import annotations

import io
import struct
import sys
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent

# 类型码 → 像素边长。icp4~icp6 是老的 16/32/64，ic07~ic10 是 128~1024，
# ic11~ic14 对应各尺寸的 @2x 槽位。
SLOTS = [
    ("icp4", 16),
    ("icp5", 32),
    ("icp6", 64),
    ("ic07", 128),
    ("ic08", 256),
    ("ic09", 512),
    ("ic10", 1024),
    ("ic11", 32),
    ("ic12", 64),
    ("ic13", 256),
    ("ic14", 512),
]


def pick_largest(ico: Path) -> Image.Image:
    im = Image.open(ico)
    sizes = im.info.get("sizes") or {(im.width, im.height)}
    biggest = max(sizes, key=lambda s: s[0] * s[1])
    im.size = biggest           # PIL 的 ICO 插件靠改 size 选帧
    im.load()
    return im.convert("RGBA")


def build(ico: Path, out: Path) -> int:
    base = pick_largest(ico)
    source_edge = base.width

    chunks: list[bytes] = []
    for type_code, edge in SLOTS:
        frame = base if edge == source_edge else base.resize((edge, edge), Image.LANCZOS)
        buf = io.BytesIO()
        frame.save(buf, format="PNG")
        data = buf.getvalue()
        chunks.append(type_code.encode("ascii") + struct.pack(">I", len(data) + 8) + data)

    body = b"".join(chunks)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(b"icns" + struct.pack(">I", len(body) + 8) + body)
    return source_edge


def main() -> None:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "src/DxWorkbench.App/Assets/app.ico"
    dst = Path(sys.argv[2]) if len(sys.argv) > 2 else src.with_suffix(".icns")
    edge = build(src, dst)
    note = "（源图偏小，512/1024 是放大出来的，换一张 1024 的 PNG 会更好看）" if edge < 512 else ""
    print(f"icns: {dst}  {dst.stat().st_size:,} bytes  源图 {edge}x{edge} {note}")


if __name__ == "__main__":
    main()
