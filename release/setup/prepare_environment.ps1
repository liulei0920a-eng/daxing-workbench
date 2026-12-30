param([string]$Destination,[string]$WorkDir,[string]$Manifest,[string]$OfflineDir)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
try {
 $Destination=[IO.Path]::GetFullPath($Destination).TrimEnd('\')
 if($Destination -eq [IO.Path]::GetPathRoot($Destination).TrimEnd('\')){throw '请选择单独的安装文件夹，不要选择磁盘根目录。'}
 if($Destination.StartsWith($env:SystemRoot,[StringComparison]::OrdinalIgnoreCase)){throw '不能安装到 Windows 系统目录。'}
 # 本安装器是当前用户安装（不提升权限），装到 Program Files / ProgramData 只会以「无法写入」失败。
 foreach($root in @($env:ProgramFiles,${env:ProgramFiles(x86)},$env:ProgramData)){
  if($root -and ($Destination.Equals($root.TrimEnd('\'),[StringComparison]::OrdinalIgnoreCase) -or
     $Destination.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase))){
   throw 'Program Files、ProgramData 需要管理员权限，请改装到当前用户目录（例如 LocalAppData\Programs\DailyCheckin）。'}}
 if((Test-Path -LiteralPath $Destination) -and
    (Get-ChildItem -LiteralPath $Destination -Force | Select-Object -First 1) -and
    -not(Test-Path -LiteralPath (Join-Path $Destination 'DxWorkbench.exe'))){throw '请选择空文件夹或已有的工作台安装目录。'}
 New-Item -ItemType Directory -Force -Path $Destination,$WorkDir | Out-Null
 $probe=Join-Path $Destination ([Guid]::NewGuid().ToString('N')+'.tmp')
 [IO.File]::WriteAllText($probe,'test');Remove-Item -LiteralPath $probe
 foreach($exe in @('DxWorkbench.exe','DxCore.exe')){
  $path=Join-Path $Destination $exe
  if(Test-Path -LiteralPath $path){
   try{$f=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::None);$f.Close()}
   catch{throw '请先关闭正在运行的工作台，再重新安装。'}
  }
 }
 # 1.9.18 起没有 Python 内核：把老版本留下的那套东西清掉（约 300MB）。
 # 只删明确的旧文件/旧目录，node.exe 与验证码模型一律不碰，所以中途失败也不会把环境弄坏。
 foreach($legacy in @('DailyCheckin.exe','安装.bat','卸载.bat')){
  try{Remove-Item -LiteralPath (Join-Path $Destination $legacy) -Force -ErrorAction Stop}catch{}
 }
 $internal=Join-Path $Destination '_internal'
 if(Test-Path -LiteralPath $internal){
  foreach($legacy in @('onnxruntime','cv2','numpy','numpy.libs','PIL','greenlet','base_library.zip',
                       'python3.dll','python313.dll','MSVCP140_1.dll','msvcp140.dll','vcruntime140.dll',
                       'vcruntime140_1.dll','ucrtbase.dll','libcrypto-3-x64.dll','libssl-3-x64.dll','libffi-8.dll')){
   try{Remove-Item -LiteralPath (Join-Path $internal $legacy) -Recurse -Force -ErrorAction Stop}catch{}
  }
  foreach($pattern in @('*.pyd','api-ms-win-*.dll','*-*.dist-info')){
   try{Get-ChildItem -LiteralPath $internal -Filter $pattern -Force -ErrorAction Stop |
        ForEach-Object{Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue}}catch{}
  }
  # 旧的 playwright 包里只剩浏览器驱动：Python 包源码（_impl / async_api / sync_api / *.py）
  # 全部清掉，driver 里只留 node.exe；ddddocr 只留验证码模型。
  $pw=Join-Path $internal 'playwright'
  if(Test-Path -LiteralPath $pw){
   try{
    Get-ChildItem -LiteralPath $pw -Force -ErrorAction Stop |
     Where-Object{$_.Name -ne 'driver'} |
     ForEach-Object{Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue}
   }catch{}
  }
  foreach($keep in @(@{dir='playwright\driver';file=@('node.exe','node')},@{dir='ddddocr';file=@('common_old.onnx')})){
   $d=Join-Path $internal $keep.dir
   if(-not(Test-Path -LiteralPath $d)){continue}
   try{
    Get-ChildItem -LiteralPath $d -Force -ErrorAction Stop |
     Where-Object{$keep.file -notcontains $_.Name} |
     ForEach-Object{Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue}
   }catch{}
  }
 }
 $m=Get-Content -LiteralPath $Manifest -Raw -Encoding UTF8 | ConvertFrom-Json
 $marker=Join-Path $Destination 'env_info.json'
 $complete=$true
 foreach($part in @('_internal\playwright\driver\node.exe','_internal\ddddocr\common_old.onnx','coreclr.dll','Avalonia.Base.dll')){
  if(-not(Test-Path -LiteralPath (Join-Path $Destination $part))){$complete=$false}
 }
 if($complete -and (Test-Path -LiteralPath $marker)){
  $local=Get-Content -LiteralPath $marker -Raw -Encoding UTF8 | ConvertFrom-Json
  if($local.env -eq $m.env){Write-Output '现有运行组件可直接使用。';exit 0}
 }
 $cache=Join-Path $env:TEMP ('DailyCheckin-Installer-'+$m.env)
 New-Item -ItemType Directory -Force $cache | Out-Null
 # 先算空间再下载：环境要同时存在「下载的压缩包」和「解压后的文件」两份，再加程序本体。
 $envBytes=[int64](($m.files | Measure-Object -Property size -Sum).Sum)
 $need=$envBytes*2 + 200MB
 $free=([IO.DriveInfo]::new([IO.Path]::GetPathRoot($Destination))).AvailableFreeSpace
 if($free -lt $need){
  throw ('磁盘空间不足：本次安装约需 '+[Math]::Ceiling($need/1GB*10)/10+' GB，当前可用 '+[Math]::Floor($free/1GB*10)/10+' GB。')
 }
 Add-Type -AssemblyName System.Net.Http
 $client=[Net.Http.HttpClient]::new()
 # 环境包单卷约 80MB，慢速网络下也要给足时间；单个分卷给 30 分钟，失败再重试两次。
 $client.Timeout=[TimeSpan]::FromMinutes(30)
 $index=0
 foreach($part in $m.files){
  $index++
  $file=Join-Path $cache $part.name
  $offline=Join-Path $OfflineDir $part.name
  if(Test-Path -LiteralPath $offline){
   if((Get-FileHash -LiteralPath $offline -Algorithm SHA256).Hash -eq $part.sha256){Copy-Item -LiteralPath $offline -Destination $file -Force}
  }
  $valid=(Test-Path -LiteralPath $file) -and ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $part.sha256)
  if(-not $valid){
   $tmp=$file+'.part'
   $attempt=0
   while($true){
    $attempt++
    try{
     Write-Output ('正在下载运行组件 '+$index+'/'+$m.files.Count+'（第 '+$attempt+' 次），请保持网络连接…')
     $response=$client.GetAsync($part.url,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
     $response.EnsureSuccessStatusCode() | Out-Null
     $downloadStream=$response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
     $targetStream=[IO.File]::Create($tmp);$buffer=New-Object byte[] 262144
     $done=0L;$last=-1
     try{
      while(($n=$downloadStream.Read($buffer,0,$buffer.Length)) -gt 0){
       $targetStream.Write($buffer,0,$n);$done+=$n
       $percent=[Math]::Floor($done*100/[Math]::Max(1,[int64]$part.size)/20)*20
       if($percent -ne $last){Write-Output ('  '+$part.name+' '+$percent+'%');$last=$percent}
      }
     }finally{$targetStream.Dispose();$downloadStream.Dispose();$response.Dispose()}
     if((Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash -ne $part.sha256){throw '下载文件校验失败。'}
     Move-Item -LiteralPath $tmp -Destination $file -Force
     break
    }catch{
     Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
     if($attempt -ge 3){throw}
     Write-Output ('下载中断：'+$_.Exception.Message+'，3 秒后重试…')
     Start-Sleep -Seconds 3
    }
   }
  }
  Write-Output ('正在校验和解压运行组件 '+$index+'/'+$m.files.Count+'…')
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip=[IO.Compression.ZipFile]::OpenRead($file)
  try{
   foreach($entry in $zip.Entries){
    $path=[IO.Path]::GetFullPath((Join-Path $WorkDir $entry.FullName))
    if(-not $path.StartsWith([IO.Path]::GetFullPath($WorkDir).TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw '安装资源路径校验失败。'}
   }
  }finally{$zip.Dispose()}
  Expand-Archive -LiteralPath $file -DestinationPath $WorkDir -Force
 }
 $client.Dispose()
 $envDir=Join-Path $WorkDir 'DailyCheckin'
 foreach($part in @('_internal\playwright\driver\node.exe','_internal\ddddocr\common_old.onnx','env_info.json')){
  if(-not(Test-Path -LiteralPath (Join-Path $envDir $part))){throw '运行组件不完整，请重试安装。'}
 }
 $info=Get-Content -LiteralPath (Join-Path $envDir 'env_info.json') -Raw -Encoding UTF8 | ConvertFrom-Json
 if($info.env -ne $m.env){throw '运行组件版本不匹配。'}
 Write-Output '运行组件已就绪。'
 exit 0
}catch{
 Write-Output ('安装准备失败：'+$_.Exception.Message)
 exit 1
}
