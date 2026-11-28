param(
    [string]$Release = "unknown"
)

$marker = Join-Path ([System.IO.Path]::GetTempPath()) "autofix-publish-marker.txt"
"rolled back $Release at $(Get-Date -Format o)" | Set-Content -Path $marker -Encoding UTF8
Write-Output "rollback marker written: $marker"
