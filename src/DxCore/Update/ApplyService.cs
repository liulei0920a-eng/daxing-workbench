using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace DxCore.Update;

/// <summary>
/// 安装这一层：生成纯 ASCII 的 PowerShell 替换脚本，脱离启动，然后让调用方退出。
///
/// 脚本本体是从 updater.py 原样搬过来的 —— 那版在真实用户机上跑了十几个版本，
/// 里面每一条注释都对应一次线上事故（robocopy 锁文件却报 OK、cmd start 起不来界面、
/// 杀进程树把脚本一起杀掉……）。迁移只换「谁生成、谁拉起」，不动脚本逻辑。
/// </summary>
internal static class ApplyService
{
    private const string FrontendExe = PackageService.FrontendExe;
    private const string CoreExe = PackageService.CoreExe;
    private const string EnvInfoFile = PackageService.EnvInfoFile;

    private static string PsExe => Path.Combine(
        Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows",
        "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>安装目录：正常就是程序所在目录；DXB_INSTALL_DIR 仅用于隔离测试。</summary>
    public static string InstallDir()
    {
        var over = Environment.GetEnvironmentVariable("DXB_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(over)) return over;
        // AppContext.BaseDirectory 带尾部反斜杠，去掉后与 Python 版返回的
        // Path(sys.executable).parent 完全一致（界面会把这个路径显示给用户）
        return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// 是否安装版。源码运行（bin\Debug、bin\Release）时禁止自动替换，
    /// 否则会把开发目录当安装目录镜像掉。
    /// </summary>
    public static bool IsInstalled()
    {
        var dir = InstallDir().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var bin = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        return !dir.Contains(bin, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>生成替换脚本（纯 ASCII）与参数 JSON（UTF-8）。</summary>
    private static (string Script, string SpecFile) WriteApplyScript(string scriptBody, JsonObject spec, string stem)
    {
        var ps1 = Path.Combine(Path.GetTempPath(), stem + ".ps1");
        var js = Path.Combine(Path.GetTempPath(), stem + ".json");
        // 脚本必须是纯 ASCII：非 ASCII 在 PowerShell 5.1 里会被按代码页解成乱码
        foreach (var ch in scriptBody)
        {
            if (ch > 127)
                throw new UpdateException($"替换脚本含非 ASCII 字符（U+{(int)ch:X4}），无法生成。", "format");
        }
        File.WriteAllBytes(ps1, Encoding.ASCII.GetBytes(scriptBody));
        File.WriteAllText(js, spec.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        return (ps1, js);
    }

    /// <summary>
    /// 把替换脚本按原样写到指定路径，供构建期守卫检查（纯 ASCII + PowerShell 语法）。
    /// 不执行、不碰安装目录：脚本体是静态的，参数走同目录的 JSON，所以直接落盘即可。
    /// </summary>
    public static string DumpScript(string outPs1)
    {
        foreach (var ch in ApplyPs1)
        {
            if (ch > 127)
                throw new UpdateException($"替换脚本含非 ASCII 字符（U+{(int)ch:X4}），无法生成。", "format");
        }
        File.WriteAllBytes(outPs1, Encoding.ASCII.GetBytes(ApplyPs1));
        return outPs1;
    }

    /// <summary>代码更新：生成脚本并脱离启动，返回日志路径。调用方随后必须退出。</summary>
    public static string InstallAndRestart(string stageDir, string? logPath = null)
    {
        if (!IsInstalled())
            throw new UpdateException(
                "当前是源码运行模式，自动替换会覆盖源码目录，已阻止。\n"
                + "请在安装版（安装后的 DxWorkbench.exe）里执行更新，或手动下载发行版。", "disabled");

        var dst = Path.GetFullPath(InstallDir());
        var stage = Path.GetFullPath(stageDir);
        if (!File.Exists(Path.Combine(stage, CoreExe)))
            throw new UpdateException("待安装的目录不完整。", "format");
        if (string.Equals(stage, dst, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("待安装目录与当前程序目录相同，无需替换。", "format");
        // 目标必须是「已经装好的程序目录」，否则 /MIR 会把无关目录清空
        if (!File.Exists(Path.Combine(dst, CoreExe)))
            throw new UpdateException(
                $"目标目录里没有 {CoreExe}，不像安装目录，已阻止替换：\n{dst}", "format");

        // 装完启动谁：新版有界面就启动界面
        var front = File.Exists(Path.Combine(stage, FrontendExe)) ? FrontendExe : "";
        var startExe = front.Length > 0 ? Path.Combine(dst, front) : Path.Combine(dst, CoreExe);

        // 代码包（无 _internal）只覆盖代码，绝不能镜像删除本机环境
        var mode = Directory.Exists(Path.Combine(stage, "_internal")) ? "full" : "code";
        if (mode == "code")
        {
            var missing = PackageService.MissingEnv(dst);
            if (missing.Count > 0)
                throw new UpdateException(
                    "本机环境不完整（缺少 " + string.Join("、", missing) + "），不能用只更新代码的方式安装。\n"
                    + "请重新检查更新，让它把环境包一起下载下来。", "format");
        }

        var log = logPath ?? Path.Combine(PackageService.UpdateRoot(), "apply.log");
        TryWriteHeader(log, $"update\nsrc={stage}\ndst={dst}\nstart={startExe}\nmode={mode}");

        var expect = ReadVersion(stage, "build_info.json", "version");
        var spec = new JsonObject
        {
            ["src"] = stage,
            ["dst"] = dst,
            ["start"] = startExe,
            ["front"] = front,
            ["upd"] = CacheSubDir(stage),
            ["log"] = log,
            ["expect"] = expect,
            ["mode"] = mode,
            ["ui"] = new JsonObject
            {
                ["title"] = "安装更新",
                ["heading"] = expect.Length > 0 ? $"正在安装 v{expect}…" : "正在安装更新…",
                ["detail"] = "替换期间请勿关闭窗口，完成后会自动重启",
                ["preparing"] = "正在准备安装…",
                ["waiting"] = "正在等待程序退出…",
                ["copying"] = "正在替换文件，请稍候…",
                ["verifying"] = "正在校验更新文件…",
                ["restarting"] = "正在重启工作台…",
                ["done"] = "更新完成",
                ["failed"] = "更新失败，请查看更新日志",
            },
        };

        var (ps1, js) = WriteApplyScript(ApplyPs1, spec, $"dailycheckin_update_{Environment.ProcessId}");
        Launch(ps1, js);
        return log;
    }

    /// <summary>环境更新：只镜像 _internal，不动任何代码文件。</summary>
    public static string InstallEnv(string stageDir, string? logPath = null)
    {
        if (!IsInstalled())
            throw new UpdateException("源码运行模式禁止环境自动替换（会覆盖源码目录）。请在安装版里操作。", "disabled");

        var dst = Path.GetFullPath(InstallDir());
        var stage = Path.GetFullPath(stageDir);
        if (!Directory.Exists(Path.Combine(stage, "_internal")) || !File.Exists(Path.Combine(stage, EnvInfoFile)))
            throw new UpdateException("环境包不完整（缺 _internal 或 env_info.json）。", "format");
        if (string.Equals(stage, dst, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("环境包目录与安装目录相同，无需替换。", "format");
        if (!File.Exists(Path.Combine(dst, CoreExe)))
            throw new UpdateException("目标目录不像安装目录，已阻止替换。", "format");

        var front = File.Exists(Path.Combine(dst, FrontendExe)) ? FrontendExe : "";
        var startExe = front.Length > 0 ? Path.Combine(dst, front) : Path.Combine(dst, CoreExe);
        var expect = ReadVersion(stage, EnvInfoFile, "env");

        var log = logPath ?? Path.Combine(PackageService.UpdateRoot(), "env_apply.log");
        TryWriteHeader(log, $"env update\nsrc={stage}\ndst={dst}\nstart={startExe}\nexpect-env={expect}");

        var spec = new JsonObject
        {
            ["src"] = stage,
            ["dst"] = dst,
            ["start"] = startExe,
            ["front"] = front,
            ["upd"] = CacheSubDir(stage),
            ["log"] = log,
            ["expect"] = expect,
        };

        var (ps1, js) = WriteApplyScript(ApplyEnvPs1, spec, $"dailycheckin_env_{Environment.ProcessId}");
        Launch(ps1, js);
        return log;
    }

    /// <summary>
    /// 只删「update 根目录下的一级目录」（也就是 &lt;版本&gt;），apply.log 留在根目录便于排查。
    /// stage 可能是 &lt;版本&gt;\stage\DailyCheckin 这种嵌套结构，按相对路径取第一段。
    /// </summary>
    private static string CacheSubDir(string stageDir)
    {
        try
        {
            var root = Path.GetFullPath(PackageService.UpdateRoot()).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(stageDir);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "";
            var rel = full[root.Length..];
            var idx = rel.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            var first = idx < 0 ? rel : rel[..idx];
            return first.Length == 0 ? "" : Path.Combine(root, first);
        }
        catch (Exception) { return ""; }
    }

    private static string ReadVersion(string dir, string file, string key)
    {
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, file))) as JsonObject;
            return GiteeApi.Str(obj?[key]);
        }
        catch { return ""; }
    }

    private static void TryWriteHeader(string log, string body)
    {
        try
        {
            File.WriteAllText(log,
                $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {body}\n", new UTF8Encoding(false));
        }
        catch (Exception) { /* 日志写不进去不影响替换 */ }
    }

    /// <summary>
    /// 拉起 PowerShell 并立刻返回。三个标准流全部接管后丢弃：
    /// 不接管的话子进程会继承 JSONL 协议管道，robocopy 的输出直接污染协议流；
    /// 只接管不读的话，管道缓冲写满会让 robocopy 卡死。
    /// </summary>
    private static void Launch(string ps1, string js)
    {
        var psi = new ProcessStartInfo(PsExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Sta");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(ps1);
        psi.ArgumentList.Add(js);

        try
        {
            var p = Process.Start(psi) ?? throw new UpdateException("替换脚本启动失败。", "io");
            try { p.StandardInput.Close(); } catch (Exception) { }
            Drain(p.StandardOutput);
            Drain(p.StandardError);
            Store.Log($"[更新] 替换脚本已启动 pid={p.Id}（{Path.GetFileName(ps1)}）");
        }
        catch (Exception e)
        {
            // 脚本没跑起来就把临时文件清掉，别在 %TEMP% 里越堆越多
            foreach (var f in new[] { ps1, js })
            {
                try { File.Delete(f); } catch (Exception) { }
            }
            if (e is UpdateException) throw;
            throw new UpdateException($"替换脚本启动失败：{e.Message}", "io", e.ToString());
        }
    }

    private static void Drain(StreamReader reader)
    {
        var t = new Thread(() =>
        {
            try
            {
                var buf = new char[4096];
                while (reader.Read(buf, 0, buf.Length) > 0) { /* 丢弃 */ }
            }
            catch (Exception) { }
        })
        { IsBackground = true, Name = "update-ps-drain" };
        t.Start();
    }

    // ---------------------------------------------------------------- 脚本本体
    // 为什么不用 .cmd：批处理由 cmd.exe 解析，中文路径要绕代码页；实测出现过
    // robocopy 静默失败（日志 0 字节、文件一个没换，脚本还照样打 UPDATE_OK）。
    // 这里用「JSON 参数 + 纯 ASCII 脚本」，由系统自带 PowerShell 5.1 执行。
    private const string ApplyPs1 = """
$ErrorActionPreference = 'Stop'
$specPath = $args[0]
$spec = Get-Content -LiteralPath $specPath -Raw -Encoding UTF8 | ConvertFrom-Json
$log = $spec.log
$utf8 = New-Object System.Text.UTF8Encoding($false)

function W([string]$msg) {
  $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $msg + "`r`n"
  [System.IO.File]::AppendAllText($log, $line, $utf8)
}

# Optional install progress window. All visible strings come from the UTF-8
# spec so this script stays pure ASCII. Any UI failure is ignored so it can
# never block the actual replacement.
$script:uiForm = $null
$script:uiAllowClose = $false
function Ui-Start {
  try {
    if (-not $spec.ui) { return }
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $form = New-Object System.Windows.Forms.Form
    $form.Text = [string]$spec.ui.title
    $form.StartPosition = [System.Windows.Forms.FormStartPosition]::CenterScreen
    $form.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::FixedDialog
    $form.MaximizeBox = $false
    $form.MinimizeBox = $false
    $form.ControlBox = $false
    $form.TopMost = $true
    $form.ShowInTaskbar = $true
    $form.ClientSize = [System.Drawing.Size]::new(430, 132)
    try {
      $form.Font = New-Object System.Drawing.Font('Microsoft YaHei UI', 9)
      $headFont = New-Object System.Drawing.Font($form.Font, [System.Drawing.FontStyle]::Bold)
    } catch {
      $headFont = $form.Font
    }
    $head = New-Object System.Windows.Forms.Label
    $head.AutoSize = $false
    $head.Left = 20; $head.Top = 18; $head.Width = 390; $head.Height = 26
    $head.Font = $headFont
    $head.Text = [string]$spec.ui.heading
    $bar = New-Object System.Windows.Forms.ProgressBar
    $bar.Left = 20; $bar.Top = 50; $bar.Width = 390; $bar.Height = 16
    $bar.Minimum = 0; $bar.Maximum = 100; $bar.Value = 5
    $step = New-Object System.Windows.Forms.Label
    $step.AutoSize = $false
    $step.Left = 20; $step.Top = 76; $step.Width = 390; $step.Height = 22
    $step.Text = [string]$spec.ui.preparing
    $detail = New-Object System.Windows.Forms.Label
    $detail.AutoSize = $false
    $detail.Left = 20; $detail.Top = 100; $detail.Width = 390; $detail.Height = 20
    $detail.Text = [string]$spec.ui.detail
    $form.Controls.Add($head)
    $form.Controls.Add($bar)
    $form.Controls.Add($step)
    $form.Controls.Add($detail)
    $form.Add_FormClosing({
      param($sender, $e)
      if (-not $script:uiAllowClose) { $e.Cancel = $true }
    })
    $form.Show()
    $form.BringToFront()
    [System.Windows.Forms.Application]::DoEvents()
    $script:uiForm = $form
    $script:uiBar = $bar
    $script:uiStep = $step
  } catch {
    try { W ('ui start failed: ' + $_.Exception.Message) } catch { }
    $script:uiForm = $null
  }
}
function Ui-Stage([int]$pct, [string]$text) {
  try {
    if ($null -eq $script:uiForm) { return }
    if ($text) { $script:uiStep.Text = $text }
    if ($pct -ge 0) {
      if ($pct -gt 100) { $pct = 100 }
      $script:uiBar.Value = $pct
    }
    [System.Windows.Forms.Application]::DoEvents()
  } catch { }
}
function Ui-Pump {
  try {
    if ($null -ne $script:uiForm) { [System.Windows.Forms.Application]::DoEvents() }
  } catch { }
}
function Ui-Pause([int]$ms) {
  $left = $ms
  while ($left -gt 0) {
    Ui-Pump
    $chunk = 100
    if ($left -lt $chunk) { $chunk = $left }
    Start-Sleep -Milliseconds $chunk
    $left = $left - $chunk
  }
}
function Ui-Close {
  try {
    if ($null -ne $script:uiForm) {
      $script:uiAllowClose = $true
      $script:uiForm.Close()
      $script:uiForm.Dispose()
    }
  } catch { }
  $script:uiForm = $null
  $script:uiAllowClose = $false
}

# A running exe is opened by Windows with FILE_SHARE_READ only, so an exclusive
# open fails. When it succeeds the process is gone and the file can be replaced.
function Wait-Release([string]$path, [int]$maxSec) {
  if (-not (Test-Path -LiteralPath $path)) { return $true }
  for ($i = 0; $i -lt $maxSec; $i++) {
    try {
      $fs = [System.IO.File]::Open($path, [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
      $fs.Close()
      return $true
    } catch {
      Ui-Pump
      Start-Sleep -Seconds 1
    }
  }
  return $false
}

W '=== apply start ==='
W ('src=' + $spec.src)
W ('dst=' + $spec.dst)
W ('start=' + $spec.start)
Ui-Start
Ui-Stage 10 ([string]$spec.ui.preparing)
Ui-Stage 20 ([string]$spec.ui.waiting)

$core = Join-Path $spec.dst 'DxCore.exe'
$okCore = Wait-Release $core 180
$okUi = $true
if ($spec.front) { $okUi = Wait-Release (Join-Path $spec.dst $spec.front) 180 }
W ("files released: core=$okCore ui=$okUi")
Ui-Stage 40 ([string]$spec.ui.copying)


# robocopy reports 4/5 ("mismatched") when a file is locked, and that is NOT a
# hard error in its exit code. Trusting rc alone once produced an install where
# DxCore.exe and build_info.json were still the old version while the log
# said UPDATE_OK. So: verify the destination version, and retry the copy.
$expectOk = $false
$rc = 0
# mode=code means the payload is a code-only package: the environment already on
# this machine is being reused. /MIR would delete it, so use /E (copy, keep
# extra files) instead. mode=full mirrors the whole tree.
$mode = 'full'
if ($spec.mode) { $mode = $spec.mode }
$rcArgs = @($spec.src, $spec.dst, '/R:5', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
if ($mode -eq 'code') { $rcArgs += '/E' } else { $rcArgs += '/MIR' }
W ('mode=' + $mode)
for ($t = 1; $t -le 3; $t++) {
  Ui-Stage (45 + $t * 5) ([string]$spec.ui.copying)
  & "$env:SystemRoot\System32\robocopy.exe" @rcArgs
  $rc = $LASTEXITCODE
  W ("robocopy attempt $t rc=$rc")
  if ($rc -lt 8) {
    $bi = Join-Path $spec.dst 'build_info.json'
    $v = ''
    if (Test-Path -LiteralPath $bi) {
      try {
        $v = (Get-Content -LiteralPath $bi -Raw -Encoding UTF8 | ConvertFrom-Json).version
      } catch {
        $v = ''
      }
    }
    W ('installed version=' + $v)
    if ((-not $spec.expect) -or ($v -eq $spec.expect)) {
      # The version file can be replaced while the executables stay locked.
      # Compare the real binaries too, otherwise a half-upgraded install
      # reports UPDATE_OK and then fails to start.
      $same = $true
      foreach ($f in @('DxCore.exe', 'DxWorkbench.exe')) {
        $s = Join-Path $spec.src $f
        $d = Join-Path $spec.dst $f
        if (-not (Test-Path -LiteralPath $s)) { continue }
        if (-not (Test-Path -LiteralPath $d)) { $same = $false; W ("missing $f"); break }
        $hs = (Get-FileHash -LiteralPath $s -Algorithm SHA256).Hash
        $hd = (Get-FileHash -LiteralPath $d -Algorithm SHA256).Hash
        if ($hs -ne $hd) { $same = $false; W ("hash mismatch $f"); break }
      }
      if ($same -and $mode -eq 'code') {
        # Code-only update must never cost us the environment.
        foreach ($d in @('_internal\playwright\driver\node.exe',
                         '_internal\ddddocr\common_old.onnx')) {
          if (-not (Test-Path -LiteralPath (Join-Path $spec.dst $d))) {
            $same = $false; W ('environment missing in dst: ' + $d); break
          }
        }
      }
      if ($same) {
        $expectOk = $true
        break
      }
    }
    W ('version mismatch, expected ' + $spec.expect)
  }
  # Locked leftovers: wait for the holder to go away, then copy again.
  if (-not $okCore) { $okCore = Wait-Release $core 60 }
  if (-not $okUi) { $okUi = Wait-Release (Join-Path $spec.dst $spec.front) 60 }
  Start-Sleep -Seconds 3
}

if (-not $expectOk) {
  W 'UPDATE_FAILED files not replaced'
  Ui-Stage (0) ([string]$spec.ui.failed)
  Ui-Pause 2500
  Ui-Close
  # Do not start a half-replaced install: it would come up broken.
  Remove-Item -LiteralPath $specPath -Force -ErrorAction SilentlyContinue
  Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
  exit 1
}

$n = @(Get-ChildItem -LiteralPath $spec.dst -Recurse -File -ErrorAction SilentlyContinue).Count
W ("UPDATE_OK files=$n")
Ui-Stage 85 ([string]$spec.ui.verifying)

if ($spec.upd) {
  Remove-Item -LiteralPath $spec.upd -Recurse -Force -ErrorAction SilentlyContinue
}
# The freshly written exe can stay locked by the antivirus for 1-2 minutes.
# Starting the GUI during that window makes it fail to spawn the backend
# (access denied), so wait until the files are really released.
$postCore = Wait-Release $core 30
$post2 = $true
if ($spec.front) { $post2 = Wait-Release (Join-Path $spec.dst $spec.front) 30 }
W ("post-copy release: core=$postCore ui=$post2")
if ($spec.start) {
  W ('starting ' + $spec.start)
  Ui-Stage 95 ([string]$spec.ui.restarting)
  try {
    # Start the GUI the way a double click would (cmd start -> ShellExecute).
    # Using .NET Process.Start directly starts the GUI fine, but the GUI then
    # fails to spawn the backend (exit 5) and the user sees "backend not
    # connected" - even "reconnect" does not help. ShellExecute works.
    $psi2 = New-Object System.Diagnostics.ProcessStartInfo
    # Must stay quoted: a bare $env:SystemRoot\System32\cmd.exe is parsed as ONE
    # variable named "SystemRoot\System32\cmd.exe" and kills the whole script
    # with a ParserError (v1.6.23 shipped that and every update silently did
    # nothing). Inside quotes the backslash ends the variable name.
    $psi2.FileName = "$env:SystemRoot\System32\cmd.exe"
    $psi2.Arguments = '/c start "" "' + $spec.start + '"'
    $psi2.WorkingDirectory = $spec.dst
    $psi2.UseShellExecute = $false
    $psi2.CreateNoWindow = $true
    [System.Diagnostics.Process]::Start($psi2) | Out-Null
    W 'started'
  } catch {
    W ('start failed: ' + $_.Exception.Message)
  }
}
Ui-Stage 100 ([string]$spec.ui.done)
Ui-Pause 500
Ui-Close

Remove-Item -LiteralPath $specPath -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
""";

    // 环境独立更新：只镜像 stage 的 _internal 到安装目录，绝不碰代码文件。
    // 与代码更新共用同一套 Wait-Release / 重试 / 校验 / 重启机制，避免重蹈
    // 「robocopy 锁文件 → 版本没换 → 却打 UPDATE_OK」的覆辙。
    private const string ApplyEnvPs1 = """
$ErrorActionPreference = 'Stop'
$specPath = $args[0]
$spec = Get-Content -LiteralPath $specPath -Raw -Encoding UTF8 | ConvertFrom-Json
$log = $spec.log
$utf8 = New-Object System.Text.UTF8Encoding($false)

function W([string]$msg) {
  $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $msg + "`r`n"
  [System.IO.File]::AppendAllText($log, $line, $utf8)
}

function Wait-Release([string]$path, [int]$maxSec) {
  if (-not (Test-Path -LiteralPath $path)) { return $true }
  for ($i = 0; $i -lt $maxSec; $i++) {
    try {
      $fs = [System.IO.File]::Open($path, [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
      $fs.Close()
      return $true
    } catch {
      Start-Sleep -Seconds 1
    }
  }
  return $false
}

W '=== env apply start ==='
W ('src=' + $spec.src)
W ('dst=' + $spec.dst)

$core = Join-Path $spec.dst 'DxCore.exe'
$okCore = Wait-Release $core 180
W ("files released: core=$okCore")

# stage _internal is the complete environment layer; /MIR mirrors only this
# subtree, so code files (exe / dll / build_info) in dst are never touched.
$envSrc = Join-Path $spec.src '_internal'
$envDst = Join-Path $spec.dst '_internal'
if (-not (Test-Path -LiteralPath $envSrc)) {
  W 'ENV_UPDATE_FAILED missing _internal in stage'
  Remove-Item -LiteralPath $specPath -Force -ErrorAction SilentlyContinue
  Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
  exit 1
}

# env_info.json lives at stage root (not inside _internal), so the /MIR above
# never copies it. Sync it BEFORE the version check, otherwise we compare the
# old version and always fail.
$srcInfo = Join-Path $spec.src 'env_info.json'
if (Test-Path -LiteralPath $srcInfo) {
  Copy-Item -LiteralPath $srcInfo -Destination (Join-Path $spec.dst 'env_info.json') -Force
  W 'env_info.json synced'
}

$expectOk = $false
$rcArgs = @($envSrc, $envDst, '/R:5', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/MIR')
for ($t = 1; $t -le 3; $t++) {
  & "$env:SystemRoot\System32\robocopy.exe" @rcArgs
  $rc = $LASTEXITCODE
  W ("robocopy attempt $t rc=$rc")
  if ($rc -lt 8) {
    # version is read from env_info.json; code build_info must stay untouched
    $v = ''
    $ei = Join-Path $spec.dst 'env_info.json'
    if (Test-Path -LiteralPath $ei) {
      try { $v = (Get-Content -LiteralPath $ei -Raw -Encoding UTF8 | ConvertFrom-Json).env } catch { $v = '' }
    }
    W ('installed env=' + $v)
    if ((-not $spec.expect) -or ($v -eq $spec.expect)) {
      # spot-check the two runtime deps so a half-installed env is never reported OK
      $need = @('playwright\driver\node.exe', 'ddddocr\common_old.onnx')
      $all = $true
      foreach ($d in $need) {
        if (-not (Test-Path -LiteralPath (Join-Path $envDst $d))) {
          $all = $false; W ('missing dep: ' + $d); break
        }
      }
      if ($all) { $expectOk = $true; break }
    }
    W ('env mismatch, expected ' + $spec.expect)
  }
  if (-not $okCore) { $okCore = Wait-Release $core 60 }
  Start-Sleep -Seconds 3
}

if (-not $expectOk) {
  W 'ENV_UPDATE_FAILED environment not replaced'
  Remove-Item -LiteralPath $specPath -Force -ErrorAction SilentlyContinue
  Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
  exit 1
}

$n = @(Get-ChildItem -LiteralPath $envDst -Recurse -File -ErrorAction SilentlyContinue).Count
W ("ENV_UPDATE_OK files=$n")

if ($spec.upd) {
  Remove-Item -LiteralPath $spec.upd -Recurse -Force -ErrorAction SilentlyContinue
}

if ($spec.start) {
  W ('starting ' + $spec.start)
  try {
    $psi2 = New-Object System.Diagnostics.ProcessStartInfo
    $psi2.FileName = "$env:SystemRoot\System32\cmd.exe"
    $psi2.Arguments = '/c start "" "' + $spec.start + '"'
    $psi2.WorkingDirectory = $spec.dst
    $psi2.UseShellExecute = $false
    $psi2.CreateNoWindow = $true
    [System.Diagnostics.Process]::Start($psi2) | Out-Null
    W 'started'
  } catch {
    W ('start failed: ' + $_.Exception.Message)
  }
}

Remove-Item -LiteralPath $specPath -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
""";
}
