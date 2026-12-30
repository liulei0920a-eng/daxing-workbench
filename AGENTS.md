# 大星网络工作台开发约定

当前架构是 Avalonia 11 + .NET 10，唯一业务内核为 `src/DxCore`。
先读 `docs/agent-workflow.md`；业务模块在 `src/DxCore/<业务>/`，组装入口为
`Domains/Domains.cs`。页面在 App 的 ViewModels/Views，导航由 PageCatalog 登记。

## 开发与验证

使用 Python 3.9+（推荐 3.13）与 .NET 10 SDK。以下命令适用于 Windows/macOS：

```
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
python tools/dev.py plugin-check
```

统一用 `--work <目录>` 或 `DXB_WORK` 指定构建目录；默认 `.work/`。
入口自动为检查建立独立的 DXB_DATA_DIR、DXB_CACHE_DIR，并启用模拟计划任务。
直接调用内核时也必须隔离这些目录，不得用真实配置做回归。
界面探针仅验证 VM 加载/数据；test 还执行 Avalonia 控件渲染、对比度与布局边界回归。
设置 DXB_UI_SCREENSHOTS 可输出隔离示例截图；原生字体、DPI 与系统对话框仍须实际窗口验收。

## 代码规则

- 新模块实现 IDxModule，构造注入 IConfigStore/ITaskRunner 与能力接口。
- 局部配置保存使用 IConfigStore.Update；回调内只读改配置，不能执行网络或长任务。
- 新 RPC 请求和响应写明确 DTO；既有方法名与 JSON 字段保持兼容。
- 长任务通过 ITaskRunner/Jobs 的有界队列，入口和循环配合 job.Check；完成必须读取任务终态。
- 不在 job 中同步等待另一个排队 job；同组额度有限，工作流直接 await 各步骤。
- 配置存储格式迁移默认只预览，实际迁移前退出其他实例；只用隔离数据验证迁移与回滚。
- RPC 回调不能阻塞传输读线程；界面属性变更通过 UI dispatcher。
- 改契约后先 build，再 `python tools/dev.py sync-rpc`，随后重新 build/test/probe。
- 不手改 RpcGenerated.cs 或生成的 docs/api.md。
- 所有维护版本只改根目录 version.json；运行版本由编译元数据生成。
- 个人插件仅接受受限 JSON 清单，安装标识以 local: 开头。社区插件只接受签名声明包，安装与停用动态生效。官方 .dxn 更新重启切换，DLL 调试只用隔离目录。见 docs/plugins.md。
- 界面颜色引用 Tokens.axaml；不提交账号、令牌、浏览器 profile、截图和构建产物。

## 发布

Windows 用原 build.py/make_release.py/make_installer.py，Mac 用 build_mac.sh。
产物生成后保存 release-manifest.json，记录内置版本、源码摘要、提交、平台和文件哈希。
上传脚本会先校验，源码或产物变化必须重建，禁止把旧包改名当作新版本。
`python tools/dev.py verify-release --manifest <清单>` 只验证，不上传或安装。
明确区分本机通过、CI 通过和 Windows/macOS 实机验收，不把未运行的检查写成通过。
