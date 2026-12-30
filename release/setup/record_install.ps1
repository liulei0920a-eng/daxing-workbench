param([string]$Target,[switch]$Remove,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
if($CheckOnly){
 try{
  foreach($name in @('DxWorkbench.exe','DxCore.exe')){
   $file=Join-Path $Target $name
   if(Test-Path -LiteralPath $file){$handle=[IO.File]::Open($file,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::None);$handle.Close()}
  }
  exit 0
 }catch{Write-Output '请先关闭工作台后重试卸载。';exit 1}
}
$dir=Join-Path $env:APPDATA 'DailyCheckin'
$path=Join-Path $dir 'install_dir.txt'
if($Remove){
 if($env:DXB_SCHEDULER_TEST -ne '1'){
  $task=Get-ScheduledTask -TaskPath '\DailyCheckin\' -TaskName 'DailyCheckin' -ErrorAction SilentlyContinue
  if($task -and $task.Actions.Execute -like ($Target+'\*')){Unregister-ScheduledTask -InputObject $task -Confirm:$false}
 }

 if(Test-Path -LiteralPath $path){
  $current=[IO.File]::ReadAllText($path,[Text.Encoding]::UTF8)
  if($current.Trim().Equals($Target.Trim(),[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $path -Force}
 }
}else{
 New-Item -ItemType Directory -Path $dir -Force | Out-Null
 [IO.File]::WriteAllText($path,$Target,[Text.UTF8Encoding]::new($false))
}
