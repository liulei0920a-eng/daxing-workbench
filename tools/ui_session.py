"""一次命令内完成的界面自测会话：启动 → 一串操作/截图 → 关闭。

沙箱会在命令结束时杀掉子进程，所以“启动后跨命令操作”不可行，
这里把整个验证流程塞进同一个进程里跑。

用法：
    python tools/ui_session.py --page gallery \
        --steps "wait:4; shot:g1; click:470,250; sleep:1; shot:g2; drag:850,520,960,610; sleep:1; shot:g3"

步骤：
    wait:秒           等待
    sleep:秒          同上
    shot:名字         截图到 screenshots/名字.png
    click:x,y         客户区坐标点击
    dblclick:x,y      客户区坐标双击
    type:文字         逐字符输入（ASCII）
    drag:x1,y1,x2,y2  客户区坐标拖拽
    key:enter         发送按键（enter/esc/tab/backspace）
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
EXE = ROOT / "src" / "DxWorkbench.App" / "bin" / "Debug" / "net10.0" / "DxWorkbench.exe"
SHOTS = ROOT / "screenshots"

user32 = ctypes.windll.user32
# 必须先把进程标成 DPI 感知，否则 SetCursorPos 的坐标会被系统按缩放比例再放大一次，
# 点哪儿都不对（125% 缩放时整体偏移 1.25 倍）。
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    user32.SetProcessDPIAware()


class RECT(ctypes.Structure):
    _fields_ = [("left", wintypes.LONG), ("top", wintypes.LONG),
                ("right", wintypes.LONG), ("bottom", wintypes.LONG)]


# 当前主窗口句柄，提前台时复用
CURRENT = {"hwnd": None}


def find_main(timeout=45.0, pid=None, title="工作台"):
    """等主窗口出现，返回 hwnd。

    机器上可能同时开着别家「工作台」（比如千牛），所以按进程号 + 标题一起认。
    """
    deadline = time.time() + timeout
    while time.time() < deadline:
        found = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def cb(hwnd, _):
            if not user32.IsWindowVisible(hwnd):
                return True
            if pid:
                p = wintypes.DWORD()
                user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
                if p.value != pid:
                    return True
            n = user32.GetWindowTextLengthW(hwnd)
            if n == 0:
                return True
            buf = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(hwnd, buf, n + 1)
            if title in buf.value and not user32.IsIconic(hwnd):
                r = RECT()
                user32.GetClientRect(hwnd, ctypes.byref(r))
                if r.right >= 900 and r.bottom >= 600:
                    found.append(hwnd)
            return True

        user32.EnumWindows(cb, 0)
        if found:
            return found[-1]
        time.sleep(0.4)
    return None


def origin_of(hwnd):
    pt = wintypes.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(pt))
    r = RECT()
    user32.GetClientRect(hwnd, ctypes.byref(r))
    return pt.x, pt.y, r.right, r.bottom


def _move(x, y):
    user32.SetCursorPos(int(x), int(y))
    time.sleep(0.08)


def diag_point(x, y):
    """打印这个屏幕坐标实际落在哪个窗口上，排查点击被谁接走。"""
    pt = wintypes.POINT(int(x), int(y))
    h = user32.WindowFromPoint(pt)
    n = user32.GetWindowTextLengthW(h)
    buf = ctypes.create_unicode_buffer(n + 1)
    user32.GetWindowTextW(h, buf, n + 1)
    cls = ctypes.create_unicode_buffer(256)
    user32.GetClassNameW(h, cls, 256)
    print(f"  点({int(x)},{int(y)}) 命中={hex(h or 0)} 类={cls.value} "
          f"标题={buf.value!r} 前台={hex(user32.GetForegroundWindow() or 0)}")


def _ensure_front():
    """把主窗口提到前台，避免点击/截屏被别的窗口截走。"""
    h = CURRENT.get("hwnd") or find_main(1)
    if not h:
        return
    CURRENT["hwnd"] = h
    fg = user32.GetForegroundWindow()
    # 右键菜单是独立弹层窗口，前台是它的时候不要抢，否则一 SetForegroundWindow 菜单就没了
    if fg and user32.GetAncestor(fg, 3) == h:   # GA_ROOTOWNER
        return
    if fg != h:
        user32.SetForegroundWindow(h)
        time.sleep(0.2)


def click(x, y):
    _ensure_front()
    _move(x, y)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.06)
    user32.mouse_event(0x0004, 0, 0, 0, 0)


def dblclick(x, y):
    _ensure_front()
    _move(x, y)
    for _ in range(2):
        user32.mouse_event(0x0002, 0, 0, 0, 0)
        time.sleep(0.02)
        user32.mouse_event(0x0004, 0, 0, 0, 0)
        time.sleep(0.06)


def rclick(x, y):
    """右键：右键菜单自测用（左键那套点不出来）。"""
    _ensure_front()
    _move(x, y)
    LAST["pos"] = (int(x), int(y))
    user32.mouse_event(0x0008, 0, 0, 0, 0)
    time.sleep(0.06)
    user32.mouse_event(0x0010, 0, 0, 0, 0)


LAST = {}


def popups_of(hwnd):
    """找出这个进程的其它可见窗口（Avalonia 的右键菜单/提示框都是独立 HWND）。"""
    pid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    found = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(h, _):
        if h == hwnd or not user32.IsWindowVisible(h):
            return True
        p = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid.value:
            return True
        r = RECT()
        if not user32.GetWindowRect(h, ctypes.byref(r)):
            return True
        if r.right - r.left < 8 or r.bottom - r.top < 8:
            return True
        found.append((h, r.left, r.top, r.right, r.bottom))
        return True

    user32.EnumWindows(cb, 0)
    return found


def menu_item(idx=0):
    """右键菜单第一项点不到就按弹层窗口的矩形算坐标：菜单从光标处往下排，
    每项约 item_h 高。这样不用猜客户区坐标。"""
    h = CURRENT.get("hwnd") or find_main(2)
    if not h:
        print("menu_item: 没主窗口")
        return
    time.sleep(0.45)
    pops = popups_of(h)
    if not pops:
        print("menu_item: 没找到弹出层")
        return
    # 只认包住刚才右击点的那个弹层（机器上还有别的浮窗/提示框）
    cx, cy = LAST.get("pos", (-1, -1))
    inside = [p for p in pops if p[1] <= cx <= p[3] and p[2] <= cy <= p[4]]
    if not inside:
        print(f"menu_item: 光标({cx},{cy})不在任何弹层里：" +
              "; ".join(f"({p[1]},{p[2]},{p[3]},{p[4]})" for p in pops))
        return
    hh, l, t, r, b = inside[0]
    print(f"menu_item: 弹层 {hex(hh)} rect=({l},{t},{r},{b})")
    click(l + 24, t + 16 + idx * 30)


def type_text(s):
    """按字符发 Unicode 键，绕开键盘布局。"""
    for ch in s:
        user32.keybd_event(0, ord(ch), 0x0004, 0)
        time.sleep(0.015)
        user32.keybd_event(0, ord(ch), 0x0004 | 0x0002, 0)
        time.sleep(0.015)


def drag(x1, y1, x2, y2, steps=20):
    _ensure_front()
    _move(x1, y1)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    for i in range(1, steps + 1):
        _move(x1 + (x2 - x1) * i / steps, y1 + (y2 - y1) * i / steps)
    time.sleep(0.1)
    user32.mouse_event(0x0004, 0, 0, 0, 0)


KEYS = {"enter": 0x0D, "esc": 0x1B, "tab": 0x09, "backspace": 0x08}


def key(name):
    vk = KEYS.get(name.lower())
    if vk is None:
        print(f"unknown key {name}")
        return
    user32.keybd_event(vk, 0, 0, 0)
    time.sleep(0.04)
    user32.keybd_event(vk, 0, 2, 0)


def wheel(x, y, notches):
    """在 (x,y) 滚动滚轮：notches>0 往上，<0 往下。每次一格 = 120。"""
    user32.SetCursorPos(int(x), int(y))
    time.sleep(0.08)
    step = 120 if notches > 0 else -120
    for _ in range(abs(int(notches))):
        user32.mouse_event(0x0800, 0, 0, step, 0)
        time.sleep(0.05)


def shot(name):
    SHOTS.mkdir(parents=True, exist_ok=True)
    r = RECT()
    hwnd = find_main(3)
    if hwnd is None:
        print("shot: 主窗口不见了")
        return
    # 别的窗口压在上面时截屏会截到别人，先把自己提到前台
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.3)
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    img = ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom))
    out = SHOTS / f"{name}.png"
    img.save(out)
    print(f"shot -> {out.name} ({img.width}x{img.height})")


def main():
    args = sys.argv[1:]
    page = ""
    steps = "wait:5; shot:auto"
    exe = EXE
    i = 0
    while i < len(args):
        a = args[i]
        if a == "--page":
            page = args[i + 1]
            i += 2
        elif a == "--steps":
            steps = args[i + 1]
            i += 2
        elif a == "--exe":
            exe = Path(args[i + 1])
            i += 2
        else:
            i += 1

    env = dict(os.environ)
    env["DOTNET_ROOT"] = str(Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft" / "dotnet")
    env["DXB_START_PAGE"] = page
    log = open(Path(os.environ.get("TEMP", "/tmp")) / "dxapp.log", "w", encoding="utf-8", errors="replace")
    # --allow-multi：界面有单实例锁，自测要能在已开着界面的机器上再起一个
    proc = subprocess.Popen([str(exe), "--allow-multi"], cwd=str(exe.parent), env=env,
                            stdout=log, stderr=subprocess.STDOUT)
    try:
        hwnd = find_main()
        if hwnd is None:
            print("主窗口没起来，看 %TEMP%\\dxapp.log")
            return 1
        user32.MoveWindow(hwnd, 120, 60, 1240, 860, True)
        time.sleep(0.6)
        user32.SetForegroundWindow(hwnd)
        CURRENT["hwnd"] = hwnd
        ox, oy, cw, ch = origin_of(hwnd)
        print(f"窗口 hwnd={hex(hwnd)} 客户区原点=({ox},{oy}) 尺寸={cw}x{ch}")

        for raw in steps.split(";"):
            s = raw.strip()
            if not s:
                continue
            name, _, val = s.partition(":")
            name = name.strip().lower()
            val = val.strip()
            if name in ("wait", "sleep"):
                time.sleep(float(val))
            elif name == "shot":
                time.sleep(0.35)
                shot(val or "auto")
            elif name == "click":
                x, y = [float(v) for v in val.split(",")]
                diag_point(ox + x, oy + y)
                click(ox + x, oy + y)
            elif name in ("dblclick", "dclick"):
                x, y = [float(v) for v in val.split(",")]
                diag_point(ox + x, oy + y)
                dblclick(ox + x, oy + y)
            elif name == "rclick":
                x, y = [float(v) for v in val.split(",")]
                diag_point(ox + x, oy + y)
                rclick(ox + x, oy + y)
            elif name == "menuitem":
                menu_item(int(val or 0))
            elif name == "type":
                type_text(val)
            elif name == "drag":
                x1, y1, x2, y2 = [float(v) for v in val.split(",")]
                drag(ox + x1, oy + y1, ox + x2, oy + y2)
            elif name == "wheel":
                wx, wy, wn = [float(v) for v in val.split(",")]
                wheel(ox + wx, oy + wy, wn)
            elif name == "key":
                key(val)
            else:
                print(f"未知步骤 {s}")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=8)
        except subprocess.TimeoutExpired:
            proc.kill()
        log.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
