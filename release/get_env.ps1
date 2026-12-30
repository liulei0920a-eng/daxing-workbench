param([string]$Dir = '.')

# Download the runtime environment package for this build and unpack it next to
# the code package. Must stay pure ASCII: it is handed to powershell -File, and
# non-ASCII characters make PowerShell 5.1 die with UnicodeEncodeError.
#
# Which environment version we need comes from build_info.json ("env" field).
# The package lives in the public repo ldaxing/huanjing. Its API download path
# (/attach_files/<id>/download) answers 401 to anonymous callers, so we use the
# public release download URL instead. From env v2 the package is a single zip.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Dir = (Resolve-Path -LiteralPath $Dir).Path
$bi = Join-Path $Dir 'build_info.json'
if (-not (Test-Path -LiteralPath $bi)) {
  Write-Output '[env] build_info.json not found'
  exit 1
}

$info = Get-Content -LiteralPath $bi -Raw -Encoding UTF8 | ConvertFrom-Json
$need = $info.env
if (-not $need) {
  Write-Output '[env] build_info.json has no env field'
  exit 1
}

$tag = 'env-' + $need
$name = 'DailyCheckin-env-' + $need + '-part1of1.zip'
$url = 'https://gitee.com/ldaxing/huanjing/releases/download/' + $tag + '/' + $name
Write-Output ('[env] need ' + $tag)

$tmp = Join-Path $env:TEMP ('dx_env_' + $need)
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$zip = Join-Path $tmp $name

Write-Output ('[env] downloading ' + $name)
try {
  Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing -TimeoutSec 1800
} catch {
  Write-Output ('[env] download failed: ' + $_.Exception.Message)
  exit 1
}

$size = (Get-Item -LiteralPath $zip).Length
# A 404 page or a truncated file would still "succeed" for Invoke-WebRequest.
if ($size -lt 10MB) {
  Write-Output ('[env] downloaded file looks wrong: ' + $size + ' bytes')
  exit 1
}
Write-Output ('[env] got ' + [math]::Round($size / 1MB, 1) + ' MB')

# Each zip stores paths as DailyCheckin/..., so unpack into the PARENT of the
# code directory, otherwise we would end up with DailyCheckin/DailyCheckin.
$parent = Split-Path -Parent $Dir.TrimEnd('\')
Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
  [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $parent)
} catch {
  Write-Output ('[env] unpack failed: ' + $_.Exception.Message)
  exit 1
}

# Verify what actually makes the app work: the browser driver, the captcha
# model and the two .NET pieces the UI loads at startup.
foreach ($f in @('_internal\playwright\driver\node.exe',
                 '_internal\ddddocr\common_old.onnx',
                 'Avalonia.Base.dll')) {
  if (-not (Test-Path -LiteralPath (Join-Path $Dir $f))) {
    Write-Output ('[env] missing after unpack: ' + $f)
    exit 1
  }
}

Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
Write-Output ('[env] ' + $tag + ' installed')
exit 0
