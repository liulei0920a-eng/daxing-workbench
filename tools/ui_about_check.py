"""在界面里点「检查更新」，用于验证关于页的更新入口是否正常。

做法：不写死坐标——先截图找出强调色按钮（唯一的 primary 按钮），
按窗口矩形与客户区原点的偏移换算成客户区坐标再点击，
弹窗里的「知道了/确定」同理（对话框里唯一的蓝底按钮）。

    .venv\\Scripts\\python.exe tools\\ui_about_check.py
"""
import ctypes
import os
import subprocess
import sys
import time
from ctypes import wintypes
from pathlib import Path

from PIL import ImageGrab

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import ui_session as U  # noqa: E402

DEFAULT_DIR = Path(os.environ.get("LOCALAPPDATA") or Path.home()) / "Programs" / "DailyCheckin"
EXE = Path(os.environ.get("DXB_UI_EXE") or (DEFAULT_DIR / "DxWorkbench.exe"))
user32 = ctypes.windll.user32
ACCENT = (43, 108, 246)   # #2B6CF6


class RECT(ctypes.Structure):
    _fields_ = [("left", wintypes.LONG), ("top", wintypes.LONG),
                ("right", wintypes.LONG), ("bottom", wintypes.LONG)]


def win_rect(hwnd):
    r = RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    return r.left, r.top, r.right, r.bottom


def shot(hwnd, name):
    l, t, r, b = win_rect(hwnd)
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.3)
    img = ImageGrab.grab(bbox=(l, t, r, b))
    out = U.SHOTS / f"{name}.png"
    img.save(out)
    print(f"shot -> {out.name} ({img.width}x{img.height})")
    return img


def find_accent(img, y_from=0, y_to=None, x_from=0):
    """返回强调色像素的包围盒。x_from 用来跳过左侧导航的高亮块。"""
    px = img.load()
    w, h = img.size
    y_to = h if y_to is None else min(h, y_to)
    xs, ys = [], []
    for y in range(y_from, y_to):
        for x in range(x_from, w):
            r, g, b = px[x, y][:3]
            if abs(r - ACCENT[0]) < 26 and abs(g - ACCENT[1]) < 26 and abs(b - ACCENT[2]) < 26:
                xs.append(x)
                ys.append(y)
    if not xs:
        return None
    return min(xs), min(ys), max(xs), max(ys)


def click_client(hwnd, cx, cy):
    pt = wintypes.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(pt))
    U._ensure_front()
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.25)
    U._move(pt.x + cx, pt.y + cy)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.06)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.4)


def click_image_point(hwnd, img, x, y):
    """img 是整窗截图，换成客户区坐标再点。"""
    l, t, _, _ = win_rect(hwnd)
    pt = wintypes.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(pt))
    click_client(hwnd, x - (pt.x - l), y - (pt.y - t))


def subwindows(owner):
    pid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(owner, ctypes.byref(pid))
    found = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(h, _):
        p = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid.value or h == owner or not user32.IsWindowVisible(h):
            return True
        r = RECT()
        user32.GetClientRect(h, ctypes.byref(r))
        if r.right > 200 and r.bottom > 60:
            n = user32.GetWindowTextLengthW(h)
            b = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(h, b, n + 1)
            found.append((h, b.value, r.right, r.bottom))
        return True

    user32.EnumWindows(cb, 0)
    return found


def main():
    env = dict(os.environ)
    env["DXB_START_PAGE"] = "update"
    log = open(Path(os.environ.get("TEMP", "/tmp")) / "dxapp_about.log", "w",
               encoding="utf-8", errors="replace")
    # --allow-multi：界面有单实例锁，自测要能在已开着界面的机器上再起一个
    proc = subprocess.Popen([str(EXE), "--allow-multi"], cwd=str(EXE.parent), env=env,
                            stdout=log, stderr=subprocess.STDOUT)
    try:
        hwnd = U.find_main()
        if not hwnd:
            print("主窗口没起来")
            return 1
        user32.MoveWindow(hwnd, 100, 50, 1230, 840, True)
        time.sleep(1.2)

        img = shot(hwnd, "about-check-1")
        box = find_accent(img, 300, 620, 200)
        if not box:
            print("没找到强调色按钮（检查更新）")
            return 2
        x = (box[0] + box[2]) // 2
        y = (box[1] + box[3]) // 2
        print(f"检查更新按钮 bbox={box} 点击({x},{y})")
        click_image_point(hwnd, img, x, y)

        d = None
        for _ in range(40):
            time.sleep(0.5)
            wins = subwindows(hwnd)
            if wins:
                d = wins[0]
                break
        if not d:
            print("没有弹出结果框")
            shot(hwnd, "about-check-no-dialog")
            return 3
        h, title, w, hh = d
        print(f"弹窗：{title!r} {w}x{hh}")
        dimg = shot(h, "about-check-dialog")
        dbox = find_accent(dimg, 0, None)
        if dbox:
            click_image_point(h, dimg, (dbox[0] + dbox[2]) // 2, (dbox[1] + dbox[3]) // 2)
            print("已点弹窗按钮")
        time.sleep(1.5)
        shot(hwnd, "about-check-2")
    finally:
        try:
            if proc.poll() is None:
                proc.terminate()
        except Exception:
            pass
        log.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
