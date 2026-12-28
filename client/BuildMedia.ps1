[CmdletBinding()]
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot 'direct')
$oldProxy=$env:GOPROXY
$oldToolchain=$env:GOTOOLCHAIN
$oldWork=$env:GOWORK
try {
    # Resolve from the existing module cache only. A missing dependency is an error.
    $env:GOPROXY='off'
    $env:GOTOOLCHAIN='local'
    $env:GOWORK='off'
    & go mod verify
    if ($LASTEXITCODE) {throw 'Go module verification failed. Run go mod download in direct first.'}
    if (!$SkipTests) {
        & go test -mod=readonly -count=1 ./...
        if ($LASTEXITCODE) {throw 'Media worker tests failed'}
    }
    & go build -mod=readonly -buildvcs=false -trimpath -ldflags='-s -w -H=windowsgui' -o ../CardRtc.exe .
    if ($LASTEXITCODE) {throw 'Media worker build failed'}
} finally {
    $env:GOPROXY=$oldProxy
    $env:GOTOOLCHAIN=$oldToolchain
    $env:GOWORK=$oldWork
    Pop-Location
}
