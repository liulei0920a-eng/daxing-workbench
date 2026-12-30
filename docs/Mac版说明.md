# macOS 版：怎么打包、怎么装

这份文档只讲 Mac 这条线。Windows 的发版流程（`tools/build.py` → `make_installer.py` → `publish_release.py`）完全没动。

---

## 一、前置条件（一台 Mac 上一次就够）

| 需要 | 检查命令 | 装法 |
|---|---|---|
| Xcode 命令行工具 | `xcode-select -p` | `xcode-select --install` |
| .NET 10 SDK | `dotnet --list-sdks` | 见下 |

.NET 10 SDK 如果没装：

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$PATH"          # 加进 ~/.zshrc 省得每次敲
```

> Apple Silicon 装 arm64 版 SDK，Intel 会自动装 x64 版，脚本会识别。

---

## 二、打包（一条命令）

```bash
cd <仓库目录>
chmod +x build_mac.sh        # 只需要一次
./build_mac.sh               # 按本机架构出包
```

想要指定架构：

```bash
./build_mac.sh arm64         # Apple Silicon
./build_mac.sh x64           # Intel
```

产物：

```
dist-mac/
├── release-manifest.json            # 发布校验清单
└── DailyCheckin-<版本>-arm64.dmg     # 拿去装别的机器
```

整个过程 2～4 分钟，主要时间花在两次 `dotnet publish` 上。

---

## 三、装到本机

```bash
open "dist-mac/DailyCheckin-<版本>-arm64.dmg"
```

打开 DMG 后将应用拖入「应用程序」，选择替换已有版本，安装完推出磁盘。构建过程自动清理临时 App，避免系统搜索出现多个工作台入口。

**自己打出来的包不会有拦截提示**（本地生成的文件不带隔离属性）。只有从网上传下来、或者拷到别人机器上的包才会被 Gatekeeper 拦。遇到的话三选一：

1. Finder 里右键点 App → **打开** → 再点一次「打开」
2. 终端：`xattr -dr com.apple.quarantine "/Applications/大星网络工作台.app"`
3. 系统设置 → 隐私与安全性 → 底部「仍要打开」

---

## 四、数据放在哪

| 内容 | 路径 |
|---|---|
| 配置、状态、日志 | `~/Library/Application Support/DailyCheckin/` |
| 配置加密密钥 | 同上，`.secret.key`（权限 0600） |
| 浏览器登录态 | 同上，`profiles/` |
| 定时任务 | `~/Library/LaunchAgents/com.daxing.dailycheckin.plist` |

想换数据目录，跟 Windows 一样：改 `storage.json` 里的 `data_dir`，或者设环境变量 `DXB_DATA_DIR`。

卸载：把 App 拖进废纸篓，再删上面那个 plist 和配置目录。

---

## 五、跟 Windows 版的差异

| 功能 | Windows | macOS |
|---|---|---|
| 界面 / 图库 / AI 修图 | ✓ | ✓ |
| 打卡（Edge + OCR 验证码） | ✓ | ✓（需装 Edge，见下） |
| 托盘 | 左键恢复窗口 | 菜单栏图标，只有菜单（Mac 的平台限制） |
| 关闭窗口 | 收进托盘，进程继续跑 | 同左 |
| 定时打卡 | 计划任务 `schtasks` | `launchd`（`launchctl list` 可查） |
| 删图 | 回收站，能还原 | 移到 `~/.Trash` |
| 复制图片到剪贴板 | ✓ | ✗ 提示「macOS 版暂不支持」 |
| 自动更新 | ✓ 走 Gitee 分卷 | ✗ 手动下 dmg 覆盖 |
| 配置加密 | DPAPI | AES-256-GCM + 本地密钥 |

### 关于浏览器

打卡走 Playwright，Windows 上固定用系统 Edge。Mac 上按这个顺序找：

1. `/Applications/Microsoft Edge.app` 存在 → 用 Edge
2. 不存在 → 用 Playwright 自带的 Chromium

**建议直接装个 Microsoft Edge for Mac**，省事且跟 Windows 行为一致。走 Chromium 的话要先下一遍浏览器：

```bash
"<App 里的 .playwright 目录>/node" "<App 里的 .playwright 目录>/package/cli.js" install chromium
```

---

## 六、验收清单（第一次装完照着点一遍）

- [ ] 双击能打开，界面正常，没有白屏
- [ ] 菜单栏出现图标，菜单里有「打开主界面」「退出」
- [ ] 点红叉，窗口消失，进程还在（活动监视器里能看到 `DxWorkbench`）
- [ ] 从菜单栏「打开主界面」能找回窗口
- [ ] 加一个账号、保存、立即打卡能跑完
- [ ] 设置每天 9:00，然后 `launchctl list | grep daxing` 能看到任务
- [ ] 产品图能浏览、能标记、能点「开始修图」
- [ ] 托盘菜单「退出」，活动监视器里 `DxWorkbench` 和 `DxCore` 都没了

---

## 七、踩坑记录

**打包时报 `拒绝访问` / `Permission denied`**
`build_mac.sh` 没有执行权限，`chmod +x build_mac.sh`。

**`dotnet publish` 报找不到 SkiaSharp**
`dotnet nuget locals all --clear` 后重试，通常是 RID 缓存串了。

**打开后界面一片空白**
大概率是 `DxCore` 没起来。看 `~/Library/Application Support/DailyCheckin/app.log`，或者终端里直接跑：
```bash
"/Applications/大星网络工作台.app/Contents/MacOS/DxWorkbench"
```
这样错误会打在终端上。

**打卡卡在启动浏览器**
Edge 没装。装一个，或者按上面「关于浏览器」那节下 Chromium。

**定时没触发**
```bash
launchctl list | grep daxing          # 有没有加载
launchctl print gui/$(id -u)/com.daxing.dailycheckin   # 看状态
```
日志在 `~/Library/Application Support/DailyCheckin/launchd.log`。
