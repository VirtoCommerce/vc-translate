<#
.SYNOPSIS
  Stops the local vc-translate dev platform and, with -Database, its PostgreSQL cluster too.
#>
param(
    [string]$Root = 'C:\vc-translate-env',
    [string]$PgBin = 'D:\PostgreSQL\bin',
    [switch]$Database
)
$pidFile = Join-Path $Root 'platform.pid'
if (Test-Path $pidFile) {
    $platformPid = [int](Get-Content $pidFile)
    $p = Get-Process -Id $platformPid -ErrorAction SilentlyContinue
    if ($p -and $p.ProcessName -eq 'dotnet') { Stop-Process -Id $platformPid -Confirm:$false; Write-Host "Stopped platform (pid $platformPid)" }
    Remove-Item $pidFile -Confirm:$false
}
else { Write-Host 'No platform.pid; if it was started another way, stop that dotnet process by hand.' }
if ($Database) { & (Join-Path $PgBin 'pg_ctl.exe') -D (Join-Path $Root 'pgdata') -m fast stop }
