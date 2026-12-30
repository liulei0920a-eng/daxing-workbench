"""version.json 的兼容读取入口。

界面标题、注册表 DisplayVersion、在线更新比对、发布脚本都从这里读，
升级时只改 version.json。
"""
import re

APP_NAME = "大星网络工作台"
APP_TITLE = "大星网络工作台 · 每日打卡 · 商品图下载 · 产品图管理 · 全能助手 · AI 应用 · 任务中心"
# Compatibility API for build/release scripts. Edit version.json only.
import json
from pathlib import Path
_manifest = json.loads(Path(__file__).with_name("version.json").read_text(encoding="utf-8"))
APP_VERSION = _manifest["version"]
APP_BUILD = _manifest["build"]
ENV_VERSION = _manifest["env"]


def parse(text: str) -> tuple:
    """'v1.1.0' / '1.1.0-beta2' -> (1, 1, 0)。无法解析时返回 (0,)。"""
    if not text:
        return (0,)
    m = re.search(r"(\d+(?:\.\d+)*)", str(text))
    if not m:
        return (0,)
    return tuple(int(x) for x in m.group(1).split("."))


def is_newer(latest: str, current: str = APP_VERSION) -> bool:
    a, b = parse(latest), parse(current)
    n = max(len(a), len(b))
    a = a + (0,) * (n - len(a))
    b = b + (0,) * (n - len(b))
    return a > b


def describe() -> str:
    return f"v{APP_VERSION}（{APP_BUILD}）"
