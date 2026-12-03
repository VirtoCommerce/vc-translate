<#
.SYNOPSIS
  Starts the local vc-translate dev platform (see setup-local-platform.ps1) and waits until /health answers.
#>
param(
    [string]$Root = 'C:\vc-translate-env',
    [string]$PgBin = 'D:\PostgreSQL\bin',
    [int]$PgPort = 5433,
    [int]$PlatformPort = 10646
)
$ErrorActionPreference = 'Stop'
$pgdata = Join-Path $Root 'pgdata'
& (Join-Path $PgBin 'pg_ctl.exe') -D $pgdata status | Out-Null
if ($LASTEXITCODE -ne 0) {
    # Started through the shell so postgres doesn't inherit this script's output handles: with '| Out-Null' the
    # script waited for the server process to exit, i.e. forever
    $pg = Start-Process (Join-Path $PgBin 'pg_ctl.exe') -ArgumentList '-D', "`"$pgdata`"", '-o', "`"-p $PgPort -c listen_addresses=localhost`"", '-l', "`"$(Join-Path $Root 'pgdata.log')`"", '-w', 'start' -WindowStyle Hidden -PassThru
    $pg.WaitForExit()
    if ($pg.ExitCode -ne 0) { throw "pg_ctl start failed with $($pg.ExitCode). See $Root\pgdata.log" }
}

$url = "http://localhost:$PlatformPort"
try { $null = Invoke-WebRequest "$url/health" -UseBasicParsing -TimeoutSec 3; Write-Host "Platform already running at $url"; return } catch { }

# Settings go to the child process only; appsettings.json stays untouched
$env:DatabaseProvider = 'PostgreSql'
$env:ConnectionStrings__VirtoCommerce = "Host=localhost;Port=$PgPort;Database=vctranslate;Username=postgres"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Serilog__MinimumLevel__Default = 'Information'
$platformDir = Join-Path $Root 'platform'
$proc = Start-Process dotnet -ArgumentList 'VirtoCommerce.Platform.Web.dll', '--urls', $url -WorkingDirectory $platformDir `
    -RedirectStandardOutput (Join-Path $Root 'platform.log') -RedirectStandardError (Join-Path $Root 'platform.err.log') -WindowStyle Hidden -PassThru
$proc.Id | Out-File -Encoding ascii (Join-Path $Root 'platform.pid')

for ($i = 0; $i -lt 300; $i++) {
    if ($proc.HasExited) { throw "Platform exited with code $($proc.ExitCode). See $Root\platform.log" }
    try { $null = Invoke-WebRequest "$url/health" -UseBasicParsing -TimeoutSec 3; Write-Host "Platform running at $url (pid $($proc.Id))"; return } catch { Start-Sleep -Seconds 2 }
}
throw "Platform did not answer within 10 minutes. See $Root\platform.log"
