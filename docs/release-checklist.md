# 发布检查清单

打包、签名与发布的详细流程见[打包与签名发布指南](packaging-and-signing.md)。

每版一个主题，补丁号 +1。任何一步失败都停止：不提交、不推送、不发包，
并在报告中写清失败步骤与下一步。不得把未运行的检查写成通过。

## 1. 基线确认

- 工作区干净（`git status` 无未提交改动）；有他人改动时停下，不覆盖。
- 本地 HEAD 与 GitHub、Gitee 的 `main` 一致；不一致先查清再动手。
- 版本只改根目录 `version.json`（补丁号 +1、`build` 写当天日期，
  环境层未变化时 `env` 不动），`docs/CHANGELOG.md` 同步新增一节。
- 标签形如 `v<版本>`，必须与 `version.json` 一致。

## 2. 门禁（推送前）

```bash
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
```

涉及插件时另加 `python tools/dev.py plugin-check`。三项全部通过才进入提交。

## 3. 提交与双平台同步

1. 只提交本版主题文件，提交信息写清主题与版本。
2. 推送 GitHub `main` 与标签 `v<版本>`。
3. 用 `sync-gitee.command` 机制把 GitHub 已公开分支快进同步到 Gitee，
   并推送同一标签到 Gitee；快进失败即停，不强推。
4. 用 `git ls-remote` 核对 GitHub 与 Gitee 的 `main` 哈希一致。

凭证、令牌与签名私钥禁止写入仓库、脚本与日志；只从本机登录态、
环境变量或用户目录读取。

## 4. 打包

- macOS：`./build_mac.sh arm64`，产物为 `dist-mac/DailyCheckin-<版本>-arm64.dmg`
  与同目录的签名清单。
- Windows：在 Windows 打包机上按现有链执行
  `tools/build.py` → `tools/make_release.py`（签名清单，私钥默认读
  `~/.workbuddy/dx-release-signing-key.pem` 或 `DXB_SIGNING_KEY`）→
  `tools/make_installer.py`（NSIS）→ `tools/publish_release.py`。
  打包机离线或通道未通时跳过并报告，不假装完成。
- 产物不进源码仓库，按现有方式发布到 GitHub / Gitee Releases。
- 发布前用清单校验产物：

```bash
python tools/dev.py verify-release --manifest <release-manifest.json>
```

源码或产物变化后必须重建，禁止把旧包改名当作新版本。

## 5. 报告

每版报告包含：主题、版本号、门禁结果、GitHub/Gitee `main` 哈希、
Mac/Windows 打包产物与位置；失败或跳过时写明原因与下一步。
明确区分本机通过、CI 通过与实机验收。
