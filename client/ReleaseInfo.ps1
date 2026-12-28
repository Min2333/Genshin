function Get-TongPingVersion {
 $source=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'app\version.js') -Raw -Encoding UTF8
 $matchesVersion=[regex]::Matches($source,"(?m)^const TP_VERSION='(\d+\.\d+\.\d+)';")
 if($matchesVersion.Count -ne 1){throw 'One app version is required'}
 return $matchesVersion[0].Groups[1].Value
}
