"""按窗口标题截图（仅供开发自测，产物进 screenshots/ 且被 .gitignore 忽略）。

用法： python tools/shot.py "大星网络工作台" screenshots/m0.png
"""
import ctypes
import sys
import time
from ctypes import wintypes
from pathlib import Path

from PIL import ImageGrab

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()


class RECT(ctypes.Structure):
    _fields_ = [("left", wintypes.LONG), ("top", wintypes.LONG),
                ("right", wintypes.LONG), ("bottom", wintypes.LONG)]


def find_window(part: str):
    found = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(hwnd, _):
        if not user32.IsWindowVisible(hwnd):
            return True
        n = user32.GetWindowTextLengthW(hwnd)
        if n == 0:
            return True
        buf = ctypes.create_unicode_buffer(n + 1)
        user32.GetWindowTextW(hwnd, buf, n + 1)
        if part in buf.value:
            found.append((hwnd, buf.value))
        return True

    user32.EnumWindows(cb, 0)
    return found


def main():
    part = sys.argv[1] if len(sys.argv) > 1 else "大星网络工作台"
    out = Path(sys.argv[2] if len(sys.argv) > 2 else "screenshots/shot.png")
    wins = find_window(part)
    if not wins:
        print("not found")
        return 1
    hwnd, title = wins[0]
    user32.SetForegroundWindow(hwnd)
    # 挪到固定位置再截：避免上一次运行留下的边缘像素混进来
    user32.MoveWindow(hwnd, 120, 60, 1240, 860, True)
    time.sleep(0.45)
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.2)
    r = RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    box = (r.left, r.top, r.right, r.bottom)
    img = ImageGrab.grab(bbox=box)
    out.parent.mkdir(parents=True, exist_ok=True)
    img.save(out)
    print(f"{title} -> {out} ({img.width}x{img.height})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
