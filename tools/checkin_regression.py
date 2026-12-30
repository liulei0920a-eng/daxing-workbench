"""Scheduled checkin and status regression tests. Uses an isolated data directory."""
import argparse
import ctypes
import hashlib
import json
import os
import subprocess
import tempfile
from datetime import datetime
from pathlib import Path
import workdir

ROOT = Path(__file__).resolve().parent.parent

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, default=ROOT / "src/DxCore/bin/Debug/net10.0/DxCore.exe")
    args = parser.parse_args()
    exe = args.exe.resolve()
    checks = []
    def check(name, ok):
        checks.append(bool(ok))
        print(("PASS " if ok else "FAIL ") + name, flush=True)
    parent = workdir.WORK / "tests"
    parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="checkin_", dir=parent) as temp:
        appdata = Path(temp)
        appdir = appdata / "DailyCheckin"
        appdir.mkdir()
        env = dict(os.environ, APPDATA=str(appdata), DXB_DATA_DIR=str(appdir),
                   DXB_TEST_FULL="1", DXB_SCHEDULER_TEST="1")
        today = datetime.now().strftime("%Y-%m-%d")
        cases = [
            ("schedule_text", {"raw": "STATE=Ready"}, "计划任务已就绪"),
            ("schedule_text", {"raw": "STATE=Running"}, "计划任务正在运行"),
            ("schedule_text", {"raw": "STATE=Disabled"}, "计划任务已禁用"),
            ("schedule_text", {"raw": "STATE=MISSING"}, "计划任务未创建"),
            ("schedule_text", {"raw": "STATE=Queued"}, "计划任务排队中"),
            # 计划任务「从未运行」时 LastRunTime 是美式短日期 11/30/1999，不能只判断开头
            ("schedule_text", {"raw": "STATE=Ready LASTRUN=11/30/1999 00:00:00 RESULT=0"},
             "计划任务已就绪 · 从未运行"),
            ("schedule_text", {"raw": "STATE=Ready LASTRUN=12/08/2026 10:00:00 RESULT=0"},
             "计划任务已就绪 · 上次运行 12/08/2026 10:00:00"),
            ("checkin_skip_today", {"last_success_date": today}, True),
            ("checkin_skip_today", {"last_success_date": "2000-01-01"}, False),
            ("checkin_skip_today", {}, False),
            ("checkin_success_state", {"result": {"ok": 1, "total": 2}}, None),
            ("checkin_success_state", {"result": {"ok": 0, "total": 0}}, None),
        ]
        reqs = [{"case": c, "payload": p} for c,p,_ in cases]
        reqs.append({"case": "checkin_success_state", "payload": {
            "result": {"ok": 2, "total": 2}, "previous": {"preserve": "value"}}})
        r = subprocess.run([str(exe), "--mode", "selftest"], env=env,
            input="".join(json.dumps(x,ensure_ascii=False)+"\n" for x in reqs),
            capture_output=True, text=True, encoding="utf-8", timeout=30)
        responses = [json.loads(x) for x in r.stdout.splitlines() if x.strip()]
        check("selftest response count", r.returncode == 0 and len(responses) == len(reqs))
        for (case,payload,want),response in zip(cases,responses):
            check(f"{case}: {str(payload)[:70]}", response.get("error") is None and response.get("result") == want)
        state = responses[-1].get("result") or {}
        check("all-success records date, count, time and preserves existing state",
            state.get("last_success_date") == today and state.get("last_success_count") == 2
            and len(state.get("last_success_time","")) == 8 and state.get("preserve") == "value")

        def run_cli(name, config, state=None, extra=(), expected=0, phrase=""):
            (appdir/"config.json").write_text(json.dumps(config),encoding="utf-8")
            (appdir/"state.json").write_text(json.dumps(state or {}),encoding="utf-8")
            r = subprocess.run([str(exe),"--mode","checkin",*extra],env=env,
                stdin=subprocess.DEVNULL,capture_output=True,text=True,encoding="utf-8",errors="replace",timeout=15)
            log=(appdir/"app.log").read_text(encoding="utf-8",errors="replace")
            check(name, r.returncode == expected and '"event":"ready"' not in r.stdout and phrase in log)
        run_cli("CLI disabled exits without browser",{"enabled":False,"accounts":[{"username":"test"}]},phrase="禁用")
        run_cli("CLI empty accounts exits without entering RPC",{"enabled":True,"accounts":[]},phrase="没有启用的账号")
        run_cli("CLI already successful today skips",{"enabled":True,"accounts":[{"username":"test"}]},
            {"last_success_date":today},phrase="跳过本次触发")
        # Own the same named mutex to verify busy and --force paths without contacting a website.
        name="Local\\DailyCheckinCheckin-"+hashlib.sha256(str(appdir).encode("utf-8")).hexdigest().upper()[:24]
        kernel = ctypes.WinDLL("kernel32",use_last_error=True)
        kernel.CreateMutexW.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_wchar_p]
        kernel.CreateMutexW.restype=ctypes.c_void_p
        kernel.ReleaseMutex.argtypes=[ctypes.c_void_p]
        kernel.CloseHandle.argtypes=[ctypes.c_void_p]
        mutex=kernel.CreateMutexW(None,True,name)
        if not mutex: raise ctypes.WinError(ctypes.get_last_error())
        try:
            run_cli("CLI rejects overlapping checkin",{"enabled":True,"accounts":[{"username":"test"}]},
                expected=1,phrase="已有打卡任务")
            run_cli("--force bypasses same-day skip",{"enabled":True,"accounts":[{"username":"test"}]},
                {"last_success_date":today},extra=("--force",),expected=1,phrase="已有打卡任务")
        finally:
            kernel.ReleaseMutex(mutex);kernel.CloseHandle(mutex)
        r = subprocess.run([str(exe),"--mode","does-not-exist"],env=env,
            stdin=subprocess.DEVNULL,capture_output=True,timeout=15)
        check("unknown CLI mode returns failure",r.returncode == 2)
    print(f"{sum(checks)}/{len(checks)} checks passed")
    return 0 if all(checks) else 1

if __name__ == "__main__":
    raise SystemExit(main())
