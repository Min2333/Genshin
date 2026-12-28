[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$File,[switch]$Release)
$ErrorActionPreference='Stop'
$target=(Resolve-Path -LiteralPath $File).Path
Push-Location -LiteralPath $PSScriptRoot
try {
    . .\ReleaseInfo.ps1
    $version=Get-TongPingVersion
    $flavor=if($Release){'release'}else{'verify'}
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.build'))
    $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /codepage:65001 /platform:x64 /out:.build\VerifyPackage.exe VerifyPackage.cs
    if($LASTEXITCODE){throw 'Verifier build failed'}
    & .\.build\VerifyPackage.exe $target $version $flavor
    if($LASTEXITCODE){throw 'Package verification failed'}
} finally { Pop-Location }
