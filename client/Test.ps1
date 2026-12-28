[CmdletBinding()]
param([switch]$Full,[switch]$InstallerFixture)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    & node app/tests/dynamic.cjs
    if($LASTEXITCODE){throw 'Adaptive policy tests failed'}
    & node app/tests/sfu-client.cjs --stub
    if($LASTEXITCODE){throw 'Mock client tests failed'}
    & python -X utf8 ..\server\test_gate.py
    if($LASTEXITCODE){throw 'Gateway tests failed'}
    if(!$Full -and !$InstallerFixture){return}
    & .\Build.ps1 -Verify
    & node app/tests/sfu-client.cjs
    if($LASTEXITCODE){throw 'Client tests with the pinned SDK failed'}
    $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /codepage:65001 /platform:x64 /define:BRIDGE_TEST /r:System.Management.dll /r:System.Web.Extensions.dll /out:.build\SfuProbe.exe SfuProbe.cs NetRoute.cs ServiceLink.cs SfuBridge.cs SfuEndpoint.cs
    if($LASTEXITCODE){throw 'Offline bridge test build failed'}
    & .\.build\SfuProbe.exe
    if($LASTEXITCODE){throw 'Bridge tests failed'}
    if($InstallerFixture){
        $run=Join-Path $PSScriptRoot ('.build\fixture-'+[guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($run)
        $p=Start-Process -FilePath "$PSScriptRoot\check.exe" -ArgumentList 'install-lab','fixture' -WindowStyle Hidden -WorkingDirectory $run -PassThru
        if(!$p.WaitForExit(60000) -or $p.ExitCode){throw 'Installer fixture failed'}
        $tail=Get-Content -LiteralPath (Join-Path $run 'entry-tests.log') -Tail 1
        if($tail -ne '38 tests passed'){throw 'Unexpected installer fixture result'}
        Write-Output $tail
    }
} finally { Pop-Location }
