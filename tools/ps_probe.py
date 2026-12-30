"""测 PowerShell 子进程在「stdin/stdout 都是管道」时的耗时（复现 serve 场景）。"""
import subprocess
import time

CMD = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
       "$ErrorActionPreference='SilentlyContinue';"
       " $t = Get-ScheduledTask -TaskPath '\\DailyCheckin\\' -TaskName 'DailyCheckin'"
       " -ErrorAction SilentlyContinue;"
       " if ($t) { Write-Output ('STATE=' + $t.State) } else { Write-Output 'STATE=MISSING' }"]

for label, kw in (("默认", {}), ("stdin=DEVNULL", {"stdin": subprocess.DEVNULL})):
    t0 = time.time()
    r = subprocess.run(CMD, capture_output=True, text=True, **kw)
    print(f"{label}: {time.time()-t0:.2f}s  out={(r.stdout or '').strip()[:60]!r}")
