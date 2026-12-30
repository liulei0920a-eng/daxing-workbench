"""一键重建开发环境：虚拟环境建在产物盘（默认 D:\\DxBuild\\.venv），不占 C 盘。

    python tools/bootstrap.py          # 建 venv + 装 requirements.txt
    python tools/bootstrap.py --check  # 只检查依赖装齐没有

依赖装完直接就能：
    python tools\\build.py             # 出完整发布目录
    python tools\\core_smoke.py        # 内核冒烟
"""
import argparse
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import workdir  # noqa: E402

ROOT = workdir.ROOT
VENV = workdir.VENV
PY = VENV / "Scripts" / "python.exe"
MIRROR = "https://mirrors.aliyun.com/pypi/simple/"


def log(msg: str) -> None:
    print(msg, flush=True)


def run(cmd) -> None:
    log("$ " + " ".join(str(c) for c in cmd))
    r = subprocess.run([str(c) for c in cmd], cwd=str(ROOT))
    if r.returncode != 0:
        sys.exit(f"失败（退出码 {r.returncode}）")


def check() -> int:
    if not PY.is_file():
        log(f"没有虚拟环境：{PY}\n先跑 python tools/bootstrap.py")
        return 1
    r = subprocess.run([str(PY), "-c",
                        "import PIL;"
                        "print('依赖齐全')"],
                       capture_output=True, text=True)
    print(r.stdout.strip() or r.stderr.strip()[-500:])
    return 0 if r.returncode == 0 else 1


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true", help="只检查依赖")
    args = ap.parse_args()

    if args.check:
        return check()

    log(f"产物根目录：{workdir.WORK}")
    if not PY.is_file():
        VENV.parent.mkdir(parents=True, exist_ok=True)
        log(f"创建虚拟环境 {VENV}")
        run([sys.executable, "-m", "venv", str(VENV)])
    log("安装依赖…")
    run([str(PY), "-m", "pip", "install", "-i", MIRROR, "-r",
         str(ROOT / "requirements.txt")])
    log("\n环境就绪。常用命令：")
    log(f"  {PY} tools\\build.py        # 构建")
    log(f"  {PY} tools\\core_smoke.py   # 内核冒烟")
    log(f"  {PY} tools\\clean_build.py --all   # 清产物")
    return 0


if __name__ == "__main__":
    sys.exit(main())
