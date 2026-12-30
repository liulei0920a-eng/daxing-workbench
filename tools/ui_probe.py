"""开发自测用：往窗口里点一下 / 拖一笔（屏幕坐标）。

用法：
    python tools/ui_probe.py click 640 380
    python tools/ui_probe.py drag 600 300 700 360
"""
import ctypes
import sys
import time

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()


class POINT(ctypes.Structure):
    _fields_ = [("x", ctypes.c_long), ("y", ctypes.c_long)]


def client_origin(title_part: str):
    """找到窗口客户区左上角的屏幕坐标。"""
    result = {}

    @ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(hwnd, _):
        if not user32.IsWindowVisible(hwnd):
            return True
        n = user32.GetWindowTextLengthW(hwnd)
        if n == 0:
            return True
        buf = ctypes.create_unicode_buffer(n + 1)
        user32.GetWindowTextW(hwnd, buf, n + 1)
        if title_part in buf.value and not user32.IsIconic(hwnd):
            r = ctypes.wintypes.RECT()
            user32.GetClientRect(hwnd, ctypes.byref(r))
            if r.right < 400 or r.bottom < 300:
                return True
            pt = POINT(0, 0)
            user32.ClientToScreen(hwnd, ctypes.byref(pt))
            result.update(x=pt.x, y=pt.y, w=r.right, h=r.bottom)
        return True

    user32.EnumWindows(cb, 0)
    return result


def _move(x, y):
    user32.SetCursorPos(int(x), int(y))
    time.sleep(0.08)


def click(x, y):
    _move(x, y)
    user32.mouse_event(0x0002, 0, 0, 0, 0)   # left down
    time.sleep(0.05)
    user32.mouse_event(0x0004, 0, 0, 0, 0)   # left up


def drag(x1, y1, x2, y2, steps=18):
    _move(x1, y1)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    for i in range(1, steps + 1):
        _move(x1 + (x2 - x1) * i / steps, y1 + (y2 - y1) * i / steps)
    user32.mouse_event(0x0004, 0, 0, 0, 0)


def main():
    cmd = sys.argv[1] if len(sys.argv) > 1 else "click"
    args = [int(float(v)) for v in sys.argv[2:]]
    origin = client_origin("工作台")
    if not origin:
        print("窗口没找到，改用绝对坐标")
        origin = {"x": 0, "y": 0}
    if cmd == "click":
        click(origin["x"] + args[0], origin["y"] + args[1])
    elif cmd == "drag":
        drag(origin["x"] + args[0], origin["y"] + args[1],
             origin["x"] + args[2], origin["y"] + args[3])
    elif cmd == "rect":
        print(origin)
    print("ok")


if __name__ == "__main__":
    main()
