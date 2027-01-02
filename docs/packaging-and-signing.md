# 打包与签名发布指南

本文整理大星网络工作台的打包、签名与发布流程，适用于维护者与 Agent。
每版执行的检查顺序见[发布检查清单](release-checklist.md)；本文讲清每一步
怎么做、产物在哪、失败时停在哪。

当前版本以根目录 `version.json` 为唯一维护源（撰写时为 v2.4.21，
2027-01-02，环境层 env v3）。版本号、标签与清单必须一致：
标签形如 `v<版本>`。

## 总览

```text
改代码/文档 → build/test/probe 门禁 → 提交 → 推 GitHub main + 标签
→ 同步 Gitee 并核对双平台哈希 → Mac 打包（dmg + 签名清单）
→ Windows 打包（Setup.exe + code.zip + 签名清单）→ 发布到发行版页面
→ 报告（主题、版本、门禁、双平台哈希、产物位置）
```

任何一步失败都停止：不提交、不推送、不发包，报告失败步骤与下一步。
不得把未运行的检查写成通过，不得把旧包改名当作新版本。

## 每日两版与门禁

维护节奏为每天上午、下午各一版，每版一个主题，补丁号 +1。
推送前门禁三项全部通过才进入提交：

```bash
python tools/dev.py build
python tools/dev.py test
python tools/dev.py probe
```

涉及插件时另加 `python tools/dev.py plugin-check`。测试使用隔离数据，
不触碰正式用户配置。工作区有他人未提交改动、或本地与 GitHub/Gitee
基线不一致时停下查清，不覆盖、不强推。

## 签名机制

- 发布清单用 RSA-PSS + SHA-256 签名，客户端内置公钥验签，绑定版本、
  平台、架构、文件长度与 SHA-256。缺签、坏签、平台/架构不符、版本
  降级或文件被篡改时，更新器停止更新。
- 公钥在仓库内：`release/release-manifest-public-key.pem`。
- 私钥只保存在维护者本机或受保护的 CI secret，禁止写入仓库、脚本
  与日志。签名工具 `tools/release_sign.py` 读取私钥的顺序：
  1. 环境变量 `DXB_SIGNING_KEY`：值以 `-----BEGIN` 开头时按 PEM 文本
     处理，否则按私钥文件路径处理；
  2. 未设置时读默认路径 `~/.workbuddy/dx-release-signing-key.pem`
     （Windows 为 `%USERPROFILE%\.workbuddy\dx-release-signing-key.pem`）。
- 私钥文件权限应收紧为仅维护者账号与系统可读。换机器打包时，维护者
  亲自把私钥放到新机器的默认路径，不要经聊天、仓库或日志传递。
- 签名后必须验签：打包脚本内部用公钥自验，发布前再独立校验：

```bash
python tools/dev.py verify-release --manifest <release-manifest.json>
```

## macOS 打包

在本机 Mac 仓库根目录执行：

```bash
./build_mac.sh arm64
```

产物在 `dist-mac/`：

- `DailyCheckin-<版本>-arm64.dmg`
- 同目录的签名清单（release manifest）

打包后校验清单并记录 dmg 的 SHA-256：

```bash
python tools/dev.py verify-release --manifest dist-mac/release-manifest.json
shasum -a 256 dist-mac/DailyCheckin-<版本>-arm64.dmg
```

macOS 发行版发布到 GitHub Releases，客户端从 GitHub 检查更新。

## Windows 打包

在 Windows 打包机上执行。打包机使用便携工具链（.NET 10 SDK、
Python 3.13、NSIS 3），工具不在系统 PATH 时须显式指定路径。
源码同步方式二选一：git 拉取官方 `main`，或把已推送标签的源码快照
传入打包机新建的发布目录；两种方式都要先核对 `version.json` 与标签
版本一致。

打包链顺序固定：

```text
python tools/build.py            # 界面 + 内核 + 环境层
python tools/make_release.py     # 代码包 + 签名清单（不带 --defer-signing 即签名）
python tools/make_installer.py --nsis <makensis.exe路径> --archives <环境 ZIP 所在目录>
python tools/publish_release.py --keep   # 发布到 Gitee 发行版
```

说明：

- `make_release.py` 产出 `DailyCheckin-<版本>-code.zip` 与签名清单
  `DailyCheckin-<版本>-manifest.json`；带 `--defer-signing` 时只出
  未签名清单，正式发布前必须去掉该参数重跑签名并验签。
- `make_installer.py` 用 NSIS 产出 `DailyCheckin-<版本>-Setup.exe`。
  环境层（env v3，两分卷）未变化时复用已发布分卷，不必重打；
  依赖变化时才运行 `make_env.py` / `publish_env.py` 重发环境包。
- 发布令牌只通过环境变量传入发布脚本，或由维护者的安全托管调用
  Gitee 接口完成；令牌不写入仓库、脚本与日志。
- Windows 发行版发布到 Gitee Releases，客户端从 Gitee 检查更新。
  产物不进源码仓库；发布后核对发行版附件清单与本地哈希一致。
- 打包机离线或通道未通时跳过 Windows 包并报告，不假装完成。

## 双平台同步与发布核对

1. 提交只包含本版主题文件，提交信息写清主题与版本。
2. 推送 GitHub `main` 与标签 `v<版本>`。
3. 用 `sync-gitee.command` 机制把 GitHub 已公开分支快进同步到
   Gitee，并推送同一标签；快进失败即停，不强推。
4. 核对双平台一致：

```bash
git ls-remote https://github.com/liulei0920a-eng/daxing-workbench.git refs/heads/main
git ls-remote https://gitee.com/ldaxing/daxing-workbench.git refs/heads/main
```

5. 仅提交源码不会触发客户端更新；必须把对应平台安装包/更新包与
   签名清单发布到发行版页面，客户端才能更新。发行版附件有配额，
   按发布脚本策略只保留最近若干版本。

## 本次更新（v2.4.21）

- 新增双语[发布检查清单](release-checklist.md) /
  [Release Checklist](release-checklist.en.md)：基线确认、推送前门禁、
  双平台同步核对、Mac/Windows 打包与签名清单校验、每版报告要素。
- 新增本文档，系统整理打包、签名与发布流程，中英双语同步维护。
- 文档完善不单独升版；版本仍以 `version.json` 与发行版页面为准，
  各平台安装包是否已发布以对应发行版页面为准。
