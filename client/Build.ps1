[CmdletBinding()]
param([switch]$Verify,[switch]$Release,[switch]$CompileOnly,[switch]$SkipGoTests)
$ErrorActionPreference='Stop'
if($Release -and $Verify){throw 'Choose either -Verify or -Release'}
if(!$Release){$Verify=$true}
Push-Location -LiteralPath $PSScriptRoot
try {
. .\ReleaseInfo.ps1
if($Release){
 & python -X utf8 check_config.py
 if($LASTEXITCODE){throw 'Release configuration rejected'}
}
& python -X utf8 restore.py --check
if($LASTEXITCODE){throw 'Restore the SDKs before building'}
& .\BuildMedia.ps1 -SkipTests:$SkipGoTests
[void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.build'))
$appVersion=Get-TongPingVersion
Set-Content -LiteralPath '.\.build\Version.g.cs' -Encoding ASCII -Value @(
 'using System.Reflection;',
 ('[assembly:AssemblyVersion("'+$appVersion+'.0")]'),
 ('[assembly:AssemblyFileVersion("'+$appVersion+'.0")]')
)
if($Verify -and !(Test-Path .build\team.bin)){
 $bytes = [byte[]]::new(32)
 [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
 [IO.File]::WriteAllBytes("$PSScriptRoot\.build\team.bin",$bytes)
}
$lib='webview\lib\net462'
$dotnet='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$argsList=@('/nologo','/optimize+','/platform:x64','/target:winexe','/codepage:65001','/r:System.Management.dll','/r:Microsoft.CSharp.dll','/r:System.Web.Extensions.dll',"/r:$lib\Microsoft.Web.WebView2.Core.dll","/r:$lib\Microsoft.Web.WebView2.WinForms.dll",
"/resource:$lib\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll","/resource:$lib\Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll",
'/resource:webview\runtimes\win-x64\native\WebView2Loader.dll,WebView2Loader.dll','/resource:webview\LICENSE.txt,WebView2-LICENSE.txt','/resource:webview\NOTICE.txt,WebView2-NOTICE.txt',
'/resource:..\licenses\LiveKit-Client-LICENSE.txt,SDK-LICENSE.txt')
$wmd='C:\Windows\System32\WinMetadata';$refs=@("/r:$wmd\Windows.Graphics.winmd","/r:$wmd\Windows.Foundation.winmd","/r:$wmd\Windows.Security.winmd")
foreach($asm in @('System.Runtime.WindowsRuntime','System.Runtime','System.Threading.Tasks','System.Runtime.InteropServices.WindowsRuntime')){$refs+="/r:"+ (Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_MSIL\$asm" -Recurse -Filter *.dll|Select-Object -First 1 -ExpandProperty FullName)}
$argsList+=$refs
if ($Release) {
 $argsList+='/resource:..\private\team.bin,group'
 $endpoint='..\private\SfuEndpoint.cs'
} else {
 $argsList+='/resource:.build\team.bin,group'
 $endpoint='SfuEndpoint.cs'
}
$argsList+='/resource:OopzButton.html,OopzButton.html'
$argsList+='/resource:CardRtc.exe,TongPing.Media.exe'
$argsList+='/resource:Media-licenses.txt,Media-licenses.txt'
foreach($file in @('index.html','ui.css','ui.js','audience.js','native-video.js','network.js','team.js','adaptive.js','meter.js','health.js','diagnosis.js','sync.js','version.js','livekit-client.umd.min.js','terminal.webp','signal.png','signal.gif','setup.html','setup.css','setup.js')){
 if(!(Test-Path -LiteralPath "app\$file" -PathType Leaf)){throw "Missing resource $file"}
 $argsList+="/resource:app\$file,$file"
}
$argsList+='/win32manifest:Native.manifest'
$argsList+='/win32icon:neon.ico'
$argsList+='/resource:neon.ico,neon.ico'
$argsList+='/resource:neon-live.ico,neon-live.ico'
if($Verify){$argsList+='/define:VERIFY';$argsList+='/out:check.exe'}else{$argsList+='/out:同屏.exe'}
& $dotnet @argsList .build\Version.g.cs Main.cs SfuBridge.cs $endpoint PanelTray.cs TrayChecks.cs PlayerName.cs SourcePicker.cs MonitorShare.cs NativeScreen.cs GameLoad.cs Audio.cs AppSound.cs WindowSupport.cs NetRoute.cs ServiceLink.cs RouteControl.cs CardLink.cs OopzLink.cs Installer.cs InstallTests.cs HeaderChild.cs HeaderThread.cs HeaderPolicy.cs Slot.cs
if($LASTEXITCODE -ne 0){throw 'Build failed'}

if($Verify){$output='check.exe'}else{$output='同屏.exe'}
if(!$CompileOnly){& .\Inspect.ps1 -File $output -Release:$Release}
Write-Output "Built $output v$appVersion"
} finally { Pop-Location }
