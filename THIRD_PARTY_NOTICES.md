# 第三方组件声明

本项目自有代码以 Apache License 2.0 授权（见 `LICENSE`）。下列第三方组件按各自许可证分发；实际发布包中还会包含这些组件的传递依赖，其许可证随 NuGet 包元数据保留。发布前请以 `dotnet list package --include-transitive` 和实际发布目录中的许可文件为准复核一次。

## 直接 NuGet 依赖

| 组件 | 版本 | 许可证 | 使用位置 |
|---|---|---|---|
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent | 11.3.23 | MIT | 界面 |
| Avalonia.Controls.ItemsRepeater | 11.1.5 | MIT | 界面 |
| CommunityToolkit.Mvvm | 8.4.0 | MIT | 界面 MVVM |
| SkiaSharp / SkiaSharp.NativeAssets.Win32 / SkiaSharp.NativeAssets.macOS | 3.116.1 | MIT（内含 Skia，BSD-3-Clause） | 图像处理 |
| Microsoft.Playwright | 1.56.0 | Apache-2.0 | 浏览器自动化 |
| ClosedXML | 0.105.0 | MIT | Excel 读写 |
| Microsoft.ML.OnnxRuntime | 1.32.0 | MIT | 验证码 OCR 推理 |
| Microsoft.Data.Sqlite | 10.0.16 | MIT（SQLite 为 Public Domain） | 本地业务数据库 |
| MySqlConnector | 2.6.2 | MIT | 远程 MySQL 同步 |
| System.Security.Cryptography.ProtectedData | 10.0.0 | MIT | Windows DPAPI 加密 |

## 运行时与外部资产

| 组件/资产 | 说明 | 许可证/状态 |
|---|---|---|
| Playwright Node.js 驱动 | 由 Microsoft.Playwright NuGet 包提供并随环境层分发 | Node.js：MIT；Playwright：Apache-2.0 |
| Microsoft Edge / Chromium | 不随本项目分发，运行时使用系统已安装的浏览器 | 由浏览器各自许可证约束 |
| `common_old.onnx`、`charset_old.json`（ddddocr 验证码模型与字符集） | **不在公开源码快照中再分发**；需从合法来源获取并由使用者自行确认许可，详见 `docs/公开快照说明.md` | 待维护者完成来源与再分发许可核对 |

## 说明

- 本项目不内置任何 Gitee/GitHub 共享访问令牌或推广邀请参数。
- 公开源码快照排除历史提交、个人配置、登录态、构建产物、签名私钥以及与模型许可尚待核对的 OCR 资产。
- 若新增第三方依赖或资产，请在 PR 中更新本文件并附许可证依据。