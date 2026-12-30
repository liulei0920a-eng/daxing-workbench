"""安装包分层：代码层（每次更新都变）vs 环境层（只在升级第三方依赖时变）。

为什么要分层：

    整个发布目录约 180MB，其中代码只有 ~85MB（大头是 82MB 的 .NET 单文件内核），
    其余 ~195MB 是几乎不变的第三方运行时：界面依赖的 .NET / Avalonia 运行时（约 100MB）、
    playwright 的 node 驱动（82MB）、验证码模型（13MB）。
    以前每次发版都要把整包重新打成 246MB 分卷，用户每次更新都要重下 246MB。

    拆成两层后：
        代码包  ~85MB  每次发版都变   → 主仓库 ldaxing/win
        环境包  ~195MB 几乎不变       → 独立仓库 ldaxing/huanjing（压缩后单卷 81MB）

    更新器先下代码包，读出它声明的环境版本，和本地已装的环境版本比对，
    一致就完全不用下环境包 —— 日常更新从 246MB 降到 85MB。

    1.9.18 起 Python 内核下线，环境层从 526MB 缩到 ~195MB（见 ENV_REQUIRED）。

判定规则刻意做成「顶层白名单 + 前缀」，不靠人工维护全量清单：
业务代码只可能落在顶层（两个 exe、界面程序集、build_info、安装脚本），
`_internal/` 与其余 dll 一律是环境。

    python tools/layers.py <发布目录>      # 打印分层结果与体积
"""
import shutil
import sys
from pathlib import Path

# 顶层的这些文件属于「代码层」
CODE_FILES = frozenset({
    "DxCore.exe",                # .NET 内核（自包含单文件）
    "DxWorkbench.exe",           # 界面启动器
    "DxWorkbench.dll",           # 界面业务程序集
    "DxWorkbench.deps.json",     # 界面依赖清单（跟着代码走）
    "DxWorkbench.runtimeconfig.json",
    "DxRuntime.dll",             # 原生插件编译引用的契约程序集（随代码层更新）
    "build_info.json",
    "get_env.ps1",               # 安装时自动拉环境包的脚本
})

# 顶层这些前缀开头的文件也属于代码层（将来新增 DxWorkbench.* 不用改这里）
CODE_PREFIXES = ("DxWorkbench", "DxCore")

# 环境层的版本标记文件，由 make_env.py 写进环境包
ENV_INFO = "env_info.json"

# 环境层必须带的运行时依赖（1.9.18 起 Python 内核下线，只剩这两件）：
#   playwright 的 node 驱动、ddddocr 的验证码模型
# 老安装把模型放在 _internal\ddddocr\ 下，新包也放这里，路径不变。
ENV_REQUIRED = (
    "_internal/playwright/driver/node.exe",
    "_internal/ddddocr/common_old.onnx",
)


def is_code(rel: Path) -> bool:
    """rel 是相对发布目录根的路径。"""
    if rel.parts[:2] == (".playwright", "package"):
        return True  # .NET protocol-matched JS driver; Node stays in the environment
    if len(rel.parts) != 1:
        return False          # 任何子目录（含 _internal）都是环境
    name = rel.name
    if name == ENV_INFO:
        return False          # 环境标记本身属于环境层
    return name in CODE_FILES or name.startswith(CODE_PREFIXES)


def split_tree(src: Path, code_dst: Path, env_dst: Path) -> tuple:
    """把 src 按层复制到两个目录，返回 (代码文件数, 环境文件数)。"""
    n_code = n_env = 0
    for p in sorted(src.rglob("*")):
        if not p.is_file():
            continue
        rel = p.relative_to(src)
        if is_code(rel):
            dst = code_dst / rel
            n_code += 1
        else:
            dst = env_dst / rel
            n_env += 1
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(p, dst)
    return n_code, n_env


def layer_of(rel: Path) -> str:
    return "code" if is_code(rel) else "env"


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import workdir  # noqa: E402

    src = Path(sys.argv[1]) if len(sys.argv) > 1 else workdir.DIST
    if not src.is_dir():
        sys.exit(f"目录不存在：{src}")
    code = env = 0
    n_code = n_env = 0
    for p in src.rglob("*"):
        if not p.is_file():
            continue
        if is_code(p.relative_to(src)):
            code += p.stat().st_size
            n_code += 1
        else:
            env += p.stat().st_size
            n_env += 1
    print(f"源目录 {src}")
    print(f"  代码层 {n_code:>4} 个文件  {workdir.human(code)}")
    print(f"  环境层 {n_env:>4} 个文件  {workdir.human(env)}")
