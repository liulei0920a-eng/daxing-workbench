# 大星网络工作台源码

- DxWorkbench.App：Avalonia 11 / .NET 10 / MVVM 界面，PageCatalog 管理页面。
- DxCore：唯一业务内核，模块通过 JSONL/stdio RPC 服务界面。
- Shared：跨前后端共享的路径规则。
- ../tests：xUnit 与 Python 回归。

从仓库根目录运行 `python tools/dev.py build/test/probe/plugin-check`（逐条运行）。
运行版本由根目录 version.json 经 MSBuild 生成元数据；不要手改生成的 RpcGenerated.cs。
完整流程见 ../docs/agent-workflow.md 与 ../AGENTS.md。
