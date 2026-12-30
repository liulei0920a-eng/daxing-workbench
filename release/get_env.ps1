param([string]$Dir = $PSScriptRoot)

# Use the same verified multi-part runtime as the Windows installer.
$ErrorActionPreference = 'Stop'
$Dir = (Resolve-Path -LiteralPath $Dir).Path
$info = Get-Content -LiteralPath (Join-Path $Dir 'build_info.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$manifest = Join-Path $Dir 'environment-manifest.json'
$m = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $info.env -or $info.env -ne $m.env -or -not $m.files) {
  throw '[env] invalid or incompatible runtime manifest'
}
$tmp = Join-Path $env:TEMP ('dx_env_' + [Guid]::NewGuid().ToString('N'))
try {
  & (Join-Path $Dir 'prepare_environment.ps1') -Destination $Dir -WorkDir $tmp -Manifest $manifest -OfflineDir $Dir
  if ($LASTEXITCODE -ne 0) { throw '[env] runtime preparation failed' }
  $stage = Join-Path $tmp 'DailyCheckin'
  if (Test-Path -LiteralPath $stage) {
    Get-ChildItem -LiteralPath $stage -Force | Copy-Item -Destination $Dir -Recurse -Force
  }
  Write-Output ('[env] installed ' + $m.env)
} finally {
  Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
