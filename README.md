# 大星网络工作台 · Daxing Workbench

**简体中文** · [English](README.en.md)　|　[官网](https://52agent.cn) · [插件市场](https://liulei0920a-eng.github.io/workbench-market/) · [开发插件](docs/plugins.md) · [贡献代码](CONTRIBUTING.md)

一款面向 Windows 和 macOS 的本地优先桌面工作台。可以用它整理商品图片、处理图文、管理本地资料和定时任务，也可以把自己的业务流程做成插件。数据留在本机，安全可靠；WorkBuddy、豆包、Codex 等 Agent 工具都可以直接开发插件。

当前版本 **v2.4.22**（2027-01-02）。本版接入官方网站 [52agent.cn](https://52agent.cn)：产品介绍、安装包下载与开发文档中心，安装包随每次更新同步；应用内「提交发布 → 开源仓库」菜单新增官网入口。各平台安装包以发行版页面为准：macOS 见 [GitHub 发行版](https://github.com/liulei0920a-eng/daxing-workbench/releases)，Windows 见 [Gitee 发行版](https://gitee.com/ldaxing/daxing-workbench/releases)。

| 从哪里开始 | 可以做什么 |
| --- | --- |
| 工作区 | 选用工具、拖动卡片排序、固定常用入口、设置启动页 |
| 插件市场 | 检查权限、安装社区工具、管理版本、下载开发 Skill |
| 开发者中心 | 粘贴 JSON，选择毛利或库存模板，预览计算后在本地安装 |
| 设置与更新 | 管理数据位置、备份配置，按需连接自己的 MySQL |

基础功能可离线使用，无需 Docker 或远程数据库。在线服务、同步与部分插件需要网络及自己的账号。原生插件可能拥有与工作台相同的权限，请先检查来源。

## 从源码运行

安装 Git、.NET 10 SDK、Python 3.9 及以上版本（推荐 3.13）。在终端执行以下命令。Windows 可将 python3 换成 python。

```sh
git clone https://github.com/liulei0920a-eng/daxing-workbench.git
cd daxing-workbench
python3 tools/dev.py build
python3 tools/dev.py run
```

首次构建需要联网还原依赖。开发配置和缓存在 `.work` 下，与正式版隔离。双语模式全局可用：顶部与右下角状态栏均可切换 **English / 简体中文**，macOS 顶部入口位于「视图」菜单。语言偏好保存在当前数据目录。部分运行日志、后端错误和第三方内容保留原文。

**v2.4.18 首次升级**　发布签名密钥已更换。旧版用户请从下方发行页手动安装一次，以后可继续在线更新。「提交发布 → 开源仓库」可查看 GitHub 与 Gitee 源码。

公开版不含可选 OCR 文件。如有合法授权，将匹配的 common_old.onnx 与 charset_old.json 放入「每日打卡」提示的数据目录下的 models 文件夹，再重启工作台。无需此功能可跳过。

在「设置与更新 → 关于与更新」点击「一键更新」，无需填写仓库地址或访问令牌。macOS 使用 [GitHub 发行版](https://github.com/liulei0920a-eng/daxing-workbench/releases)，Windows 使用 [Gitee 发行版](https://gitee.com/ldaxing/daxing-workbench/releases)。发布者上传对应平台的安装包或更新包及签名清单后，客户端才可更新。仅提交源码不会触发更新。

公开版不附带 OCR 模型和字符集。需要识别功能时，请自行配置有权使用的文件，参见[快照与资产说明](docs/公开快照说明.md)。

## 开发第一个插件

在插件市场打开开发者中心，粘贴[毛利试算模板](market/templates/profit.json)，使用默认数据预览，预期利润为 25 元，利润率为 25%。自用插件可以直接导入。公开投稿到[插件社区](https://github.com/liulei0920a-eng/workbench-market)，需同时提供简体中文和英文界面、介绍、权限说明与使用指南。

- [插件开发指南](docs/plugins.md) · [Agent 开发 Skill](skills/daxing-plugin-dev/SKILL.md) · [社区模板与校验](market/README.md)
- [架构与开发工作流](docs/agent-workflow.md) · [RPC 接口](docs/api.md) · [历史使用手册](docs/legacy-guide.md) · [更新记录](docs/CHANGELOG.md)
- [发布检查清单](docs/release-checklist.md) · [打包与签名发布指南](docs/packaging-and-signing.md) · [安装与下载](docs/安装与下载.md)

## 验证

```sh
python3 tools/dev.py test
python3 tools/dev.py probe
python3 tools/dev.py plugin-check
```

测试使用隔离数据。提交修改前请阅读[贡献指南](CONTRIBUTING.md)和[安全说明](SECURITY.md)。项目自有代码采用 [Apache-2.0](LICENSE)，保留 [NOTICE](NOTICE) 与[第三方声明](THIRD_PARTY_NOTICES.md)。
