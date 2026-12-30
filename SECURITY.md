# 安全说明

## 私密报告漏洞

请勿在公开 Issue、Discussion 或 PR 中提交可利用细节、真实账号、令牌、客户数据或复现截图。

优先通过代码托管平台的私密漏洞报告渠道提交（GitHub：仓库 **Security → Report a vulnerability**；仓库启用 GitHub Security Advisories 时可直接创建私密 advisory）。若平台暂不支持私密报告，请先通过维护者公开主页提供的联系方式请求私密渠道，再发送以下信息：

- 受影响版本、操作系统与组件（工作台 / 插件市场 / 某个插件）；
- 问题摘要与影响范围；
- 最小复现步骤（请使用合成数据并脱敏）；
- 已知的缓解方式（如有）。

收到报告后维护者会先确认收件、再评估影响并协调修复与披露时间；修复发布前请保持私密。请勿在报告中附带真实密码、API Key、访问令牌或他人数据。

## 发布与供应链安全

1. 自有代码、历史提交、第三方素材与数据许可逐项核对；OCR 模型与字符集等来源待核资产不放入公开源码快照，须从合法来源单独获取。
2. 公开仓库只使用筛查后的干净快照，不直接公开私有仓库的全历史；快照导出脚本 `tools/export_public_snapshot.py` 会排除模型资产并扫描凭据/推广参数残留。
3. 更新清单 `DailyCheckin-<版本>-manifest.json`（macOS 为 `...-manifest-<arch>.json`）由 RSA-PSS + SHA-256 私钥签名，客户端内置公钥验签；缺签、坏签、平台/架构不符、版本降级、文件长度或 SHA-256 不符都会停止下载或安装。
4. 发布签名私钥只保存在维护者本机或受保护的 CI environment secret（`DXB_SIGNING_KEY`），不进仓库、不写日志；GitHub Actions 默认 `permissions: read-all`，仅 tag 发布 job 在受保护 environment 中申请 `contents: write`，所有 action 固定到完整 commit SHA。
5. 发现问题凭据立即吊销并清理；若签名私钥泄露，停止发布、更换密钥并发布带新内置公钥的宿主版本。
6. 正式对外前用真实目标仓库跑一轮外部 PR、人工审核、签名清单校验、安装与回退验收。