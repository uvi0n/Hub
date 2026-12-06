param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'out'), [switch]$Test)
$ErrorActionPreference='Stop'
$r=$PSScriptRoot
$out=[IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($out)
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$payload='/resource:'+(Join-Path $r 'Themes.xaml')+',Hub.Themes.xaml'
$appIcons=@('Slot.png','Sync.ico','Link.ico','View.png','Blink.ico','Mix.png','Space.ico','Preset.ico') | ForEach-Object {
  $iconPath=Join-Path $r ('branding\apps\'+$_)
  if(!(Test-Path -LiteralPath $iconPath -PathType Leaf)){throw "Missing Hub card icon: $_"}
  '/resource:'+$iconPath+',Hub.AppIcon.'+$_
}
& "$fx\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:"$out\Hub.exe" /win32manifest:"$r\Hub.manifest" /win32icon:"$r\Hub.ico" $payload @appIcons ('/resource:'+(Join-Path $r 'Hub.png')+',Hub.Brand.png') /reference:"$fx\WPF\PresentationFramework.dll" /reference:"$fx\WPF\PresentationCore.dll" /reference:"$fx\WPF\WindowsBase.dll" /reference:"$fx\System.Xaml.dll" /reference:"$fx\System.Web.Extensions.dll" /reference:"$fx\Microsoft.VisualBasic.dll" "$r\Hub.cs" "$r\HubUpdate.cs" /reference:"$fx\System.IO.Compression.dll" "$r\Catalog.cs" "$r\ToolInstaller.cs" "$r\ManagedTools.cs"
if($LASTEXITCODE -ne 0){exit $LASTEXITCODE}
if($Test){
 $f=Join-Path $out 'hub-test.txt'
 $p=Start-Process -FilePath "$out\Hub.exe" -ArgumentList @('--self-test',('"'+$out+'"')) -WindowStyle Hidden -PassThru
 if(!$p.WaitForExit(30000)){Stop-Process -Id $p.Id;throw 'Hub test timed out'}
 if($p.ExitCode -ne 0){Get-Content -LiteralPath (Join-Path $out 'failure.txt');exit 2}
 if(!(Test-Path -LiteralPath $f)){throw 'Missing Hub test report'}
 Get-Content -LiteralPath $f -Encoding UTF8
}
