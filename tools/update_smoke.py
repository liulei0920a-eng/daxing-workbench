"""P6 update.* 迁移后的协议冒烟：只打只读/低风险方法，不触发真正替换。

每次运行在系统临时目录创建独立根目录（下分 data/cache 子目录），并向内核
设置 DXB_DATA_DIR、DXB_CACHE_DIR、DXB_SCHEDULER_TEST=1 做完整隔离；
结束时无论成功或异常都会关闭内核并删除整个临时根目录。

默认内核解析顺序：
    1. `--exe <路径>` 显式指定
    2. 仓库 `.work/artifacts`（dev.py build 的 Debug / Release 构建产物）
    3. `DXB_WORK` 指向目录下的 `artifacts`（若设置）
    4. dist 目录内的 `DxCore.exe`（workdir.DIST 或 `.work/dist/DxWorkbench`）
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import version  # noqa: E402
import workdir  # noqa: E402

ENV_VERSION = version.ENV_VERSION
CORE_NAME = "DxCore.exe" if os.name == "nt" else "DxCore"

ok = fail = 0


def check(name, cond, detail=""):
    global ok, fail
    if cond:
        ok += 1
        print(f"  PASS {name}")
    else:
        fail += 1
        print(f"  FAIL {name}  {detail}")


def _candidate_paths(root, env, dist_dir=None):
    root = Path(root).resolve()
    work_roots = []
    seen_roots = set()

    def add_root(path):
        path = Path(path).expanduser().resolve()
        if path not in seen_roots:
            seen_roots.add(path)
            work_roots.append(path)

    add_root(root / ".work")
    if env.get("DXB_WORK"):
        add_root(env["DXB_WORK"])

    candidates = []
    seen = set()

    def add(path):
        path = Path(path).expanduser().resolve()
        if path not in seen:
            seen.add(path)
            candidates.append(path)

    for work in work_roots:
        add(work / "artifacts" / "bin" / "DxCore" / "debug" / CORE_NAME)
        add(work / "artifacts" / "bin" / "DxCore" / "release" / CORE_NAME)
    if dist_dir:
        add(Path(dist_dir) / CORE_NAME)
    for work in work_roots:
        add(work / "dist" / "DxWorkbench" / CORE_NAME)
    return candidates


def resolve_exe(explicit=None, root=ROOT, env=None, dist_dir=None):
    """返回可用的 DxCore 路径；显式 --exe 无条件优先，缺失时明确列出已检查路径。"""
    if explicit:
        path = Path(explicit).expanduser().resolve()
        if not path.is_file():
            raise FileNotFoundError(f"指定的内核不存在：{path}")
        return path
    env = os.environ if env is None else env
    candidates = _candidate_paths(root, env, dist_dir)
    for path in candidates:
        if path.is_file():
            return path
    lines = "\n".join(f"  - {path}" for path in candidates)
    raise FileNotFoundError(
        "未找到当前构建的 DxCore，请先运行 `python tools/dev.py build` 或 `python tools/build.py`，"
        "或用 `--exe` 指定内核。\n已检查：\n" + lines
    )


def build_env(data_dir, cache_dir, base=None):
    """构造隔离的内核环境副本，不修改传入的 base。"""
    env = dict(os.environ if base is None else base)
    env["DXB_DATA_DIR"] = str(data_dir)
    env["DXB_CACHE_DIR"] = str(cache_dir)
    env["DXB_SCHEDULER_TEST"] = "1"
    return env


class Core:
    def __init__(self, data_dir, cache_dir, exe):
        env = build_env(data_dir, cache_dir)
        self.p = subprocess.Popen(
            [str(exe), "--mode", "serve"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL, env=env, text=True, encoding="utf-8", bufsize=1)
        self.events = []
        self._id = 0

    def call(self, method, params=None):
        self._id += 1
        rid = self._id
        self.p.stdin.write(json.dumps({"id": rid, "method": method, "params": params or {}}) + "\n")
        self.p.stdin.flush()
        while True:
            line = self.p.stdout.readline()
            if not line:
                raise RuntimeError("内核提前退出")
            o = json.loads(line)
            if o.get("id") == rid:
                return o
            if "event" in o:
                self.events.append(o)

    def wait_job(self, rid_resp, timeout=120):
        jid = (rid_resp.get("result") or {}).get("job")
        if not jid:
            return {"error": rid_resp.get("error") or {"message": "没有 job id"}}
        end = time.time() + timeout
        while time.time() < end:
            line = self.p.stdout.readline()
            if not line:
                raise RuntimeError("内核提前退出")
            o = json.loads(line)
            if "event" in o:
                self.events.append(o)
                if o["event"] in ("job.done", "job.failed", "job.cancelled") and \
                        (o.get("data") or {}).get("job") == jid:
                    return o
            else:
                self.events.append(o)
        return {"error": {"message": "等待 job 超时"}}

    def close(self):
        try:
            self.call("sys.shutdown")
        except Exception:
            pass
        try:
            self.p.wait(5)
        except Exception:
            self.p.kill()


def err(r):
    return (r.get("error") or {}).get("message", "")


def run_smoke(exe):
    global ok, fail
    ok = fail = 0
    root_dir = tempfile.mkdtemp(prefix="dx_p6_")
    data_dir = os.path.join(root_dir, "data")
    cache_dir = os.path.join(root_dir, "cache")
    os.makedirs(data_dir, exist_ok=True)
    os.makedirs(cache_dir, exist_ok=True)
    c = None
    try:
        c = Core(data_dir, cache_dir, exe)
        print("== update.info ==")
        r = c.call("update.info")
        res = r.get("result") or {}
        check("update.info 无错", r.get("error") is None, err(r))
        check(f"版本是 {version.APP_VERSION}", res.get("version") == version.APP_VERSION, res.get("version"))
        check("repo 默认 ldaxing/daxing-workbench", res.get("repo") == "ldaxing/daxing-workbench", res.get("repo"))
        check("frozen 是布尔（源码运行应为 false）", isinstance(res.get("frozen"), bool), res.get("frozen"))
        _dir = res.get("install_dir") or ""
        check("install_dir 指向程序目录",
              os.path.isdir(_dir) and (os.path.exists(os.path.join(_dir, "DxCore.exe"))
                                       or "net10.0" in _dir), _dir)
        check("release_url 拼对", (res.get("release_url") or "").endswith("/ldaxing/daxing-workbench/releases"), res.get("release_url"))
        check("cache_bytes 是数字", isinstance(res.get("cache_bytes"), int), res.get("cache_bytes"))
        check("staged 是对象", isinstance(res.get("staged"), dict), res.get("staged"))

        print("== update.save / skip 回读 ==")
        r = c.call("update.save", {"repo": "ldaxing/daxing-workbench", "auto_check": False})
        check("update.save 无错", r.get("error") is None, err(r))
        check("auto_check 已关", (r.get("result") or {}).get("auto_check") is False)
        r = c.call("update.info")
        check("回读 auto_check=False", (r.get("result") or {}).get("auto_check") is False)
        r = c.call("update.save", {"auto_check": True})
        check("恢复 auto_check", (r.get("result") or {}).get("auto_check") is True)

        r = c.call("update.skip", {"version": "9.9.9"})
        check("update.skip 无错", r.get("error") is None, err(r))
        check("skip 回传版本", (r.get("result") or {}).get("skipped") == "9.9.9")
        r = c.call("update.info")
        check("info 里 skipped_version 生效", (r.get("result") or {}).get("skipped_version") == "9.9.9",
              (r.get("result") or {}).get("skipped_version"))

        print("== update.check（真联网）==")
        r = c.call("update.check", {"force": True})
        if r.get("error"):
            print("  SKIP 联网失败：", err(r))
        else:
            done = c.wait_job(r)
            if done.get("event") == "job.failed":
                # 官方仓库公开，空发行列表也必须正常返回。
                check("匿名检查更新", False, (done.get("data") or {}).get("message", "")[:80])
            elif done.get("error"):
                print("  SKIP 检查更新失败：", err(done))
            else:
                res = done.get("data", {}).get("result") or {}
                check("check 有 newer 字段", "newer" in res, res)
                check("check 有 message", bool(res.get("message")), res)
                print("  →", res.get("message"), "| newer=", res.get("newer"),
                      "| version=", res.get("version"), "| size=", res.get("size"))

        print("== update.envInfo / envCheck ==")
        r = c.call("update.envInfo")
        res = r.get("result") or {}
        check("envInfo 无错", r.get("error") is None, err(r))
        check(f"envInfo.required={ENV_VERSION}", res.get("required") == ENV_VERSION, res.get("required"))
        check("envInfo.repo=huanjing", res.get("repo") == "ldaxing/huanjing", res.get("repo"))

        r = c.call("update.envCheck", {})
        if r.get("error"):
            print("  SKIP 环境检测失败：", err(r))
        else:
            done = c.wait_job(r)
            if done.get("error"):
                print("  SKIP 环境检测失败：", err(done))
            else:
                res = done.get("data", {}).get("result") or {}
                check("envCheck 有 newer", "newer" in res, res)
                print("  →", res.get("message"), "| size=", res.get("size"))

        print("== update.install 拒绝路径 ==")
        r = c.call("update.install", {})
        check("没有 stage 时报错", r.get("error") is not None and "没有待安装" in err(r), err(r))
        r = c.call("update.install", {"stage": os.path.join(ROOT, "src")})
        check("源码目录被拦", r.get("error") is not None, err(r))
        print("  →", err(r).splitlines()[0] if err(r) else "")

        print("== update.clearCache ==")
        r = c.call("update.clearCache")
        check("clearCache 无错", r.get("error") is None, err(r))
        check("clearCache 返回 freed", isinstance((r.get("result") or {}).get("freed"), int), r.get("result"))

        print("== 未知方法仍是 unknown_method ==")
        r = c.call("update.nope")
        check("update.nope 报 unknown_method",
              (r.get("error") or {}).get("code") == "unknown_method", r.get("error"))
    finally:
        if c is not None:
            c.close()
        shutil.rmtree(root_dir, ignore_errors=True)

    print(f"\n{ok}/{ok + fail} 通过")
    return 1 if fail else 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", help="显式指定 DxCore 可执行文件；默认自动选择当前构建产物或 dist 内核")
    args = parser.parse_args(argv)
    try:
        exe = resolve_exe(args.exe, root=ROOT, env=os.environ, dist_dir=workdir.DIST)
    except FileNotFoundError as error:
        print(f"无法运行 update_smoke：{error}", file=sys.stderr)
        return 2
    print(f"内核：{exe}")
    return run_smoke(exe)


if __name__ == "__main__":
    sys.exit(main())