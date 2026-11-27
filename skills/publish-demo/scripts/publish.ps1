param(
    [string]$Release = "unknown"
)

$marker = Join-Path ([System.IO.Path]::GetTempPath()) "autofix-publish-marker.txt"
"published $Release at $(Get-Date -Format o)" | Set-Content -Path $marker -Encoding UTF8
Write-Output "marker written: $marker"
