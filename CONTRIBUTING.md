# 参与开发

[English](CONTRIBUTING.en.md) · [项目首页](README.md)

本项目自有代码采用 **Apache License 2.0**（见 [LICENSE](LICENSE)）。提交 Pull Request 即表示你同意将贡献以同一许可证授权给项目；请在提交信息或 PR 中附 `Signed-off-by`（Developer Certificate of Origin）。

- 自用插件直接在工作台导入，无需投稿。按[开发文档](docs/plugins.md)试跑样例后，公开分享时再导出投稿清单。
- 添加声明式插件请阅读 [社区目录说明](market/README.md)，[独立社区仓库](https://github.com/liulei0920a-eng/workbench-market)接受 JSON 数据变更，无需修改宿主。
- 需要新能力时，请先描述业务场景、必要输入、权限范围和滥用风险。不要用清单拼接命令或放开任意 RPC。
- 修改宿主请先读 [开发工作流](docs/agent-workflow.md) 和 [插件架构](docs/plugins.md)。仅用隔离配置与合成数据。更改契约后执行 `build`、`sync-rpc`、`build`、`test`、`probe` 和 `plugin-check`。
- PR 请列明影响平台、可复现步骤、授权变化、兼容性、回退方法与实际跑过的测试。涉及界面请附脱敏的浅色和深色示例。
- 不提交客户资料、认证信息、开发机路径、私钥、浏览器资料、测试数据库、安装包、共享访问令牌或推广邀请参数。见 [安全说明](SECURITY.md)。
- 新增第三方依赖或素材请同步更新 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)，并确认许可证兼容 Apache-2.0。
- 所有新增和更新的插件须提供简体中文和英文版本，包括界面、市场介绍、权限说明和使用文档。按[插件双语验收要求](docs/plugins.md)分别测试两种语言。桌面端固定文案在 src/DxWorkbench.App/Assets/Strings.json 中成对维护，避免翻译业务数据。
