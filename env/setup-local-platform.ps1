<#
.SYNOPSIS
  Builds an isolated local Virto Commerce platform for vc-translate development (VCST-6666).

.DESCRIPTION
  Everything lives under -Root; nothing system-wide is installed or changed:
    <Root>\pgdata     own PostgreSQL cluster (trust auth, localhost only) on -PgPort, using existing PostgreSQL binaries
    <Root>\tools      vc-build (VirtoCommerce.GlobalTool) as a local tool
    <Root>\platform   platform + the stable commerce bundle + latest Catalog/Seo/LuceneSearch + the Vue back office (AdminShell)
  Then starts the platform, creates an API key for 'admin' directly in the database
  (no password needed) and writes it to spikes/.vc-local.env (git-ignored).
  Finally seeds the test catalog with spikes/seed-test-catalog.ps1.

  Re-runnable: steps that are already done are skipped.

.EXAMPLE
  ./env/setup-local-platform.ps1 -PgBin 'D:\PostgreSQL\bin'
#>
param(
    [string]$Root = 'C:\vc-translate-env',
    [Parameter(Mandatory)] [string]$PgBin,
    [int]$PgPort = 5433,
    [int]$PlatformPort = 10646,
    [string]$PlatformVersion = '3.1096.0',
    [string]$VcBuildVersion = '3.1001.0',
    # AdminShell is the back office UI (Vue, vc-shell): since platform 3.1095 the back office is a module of its own,
    # and without one the platform has no admin pages, only the REST API. VirtoCommerce.AdminAngularJs is the older
    # AngularJS back office; install one or the other.
    [string[]]$Modules = @('VirtoCommerce.Catalog', 'VirtoCommerce.Seo', 'VirtoCommerce.LuceneSearch', 'VirtoCommerce.AdminShell'),
    # Re-install -Modules on an existing install (platform must be stopped)
    [switch]$UpdateModules
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$psql = Join-Path $PgBin 'psql.exe'
New-Item -ItemType Directory -Force -Path $Root | Out-Null

# 1. PostgreSQL cluster
$pgdata = Join-Path $Root 'pgdata'
if (-not (Test-Path (Join-Path $pgdata 'PG_VERSION'))) {
    & (Join-Path $PgBin 'initdb.exe') -D $pgdata -U postgres -A trust -E UTF8 --locale=C | Out-Null
    Write-Host "Initialized PostgreSQL cluster in $pgdata"
}
# start-platform.ps1 starts the cluster (without inheriting this script's output handles) and the platform; here only
# the cluster is needed, so start it the same way
& (Join-Path $PgBin 'pg_ctl.exe') -D $pgdata status | Out-Null
if ($LASTEXITCODE -ne 0) {
    $pg = Start-Process (Join-Path $PgBin 'pg_ctl.exe') -ArgumentList '-D', "`"$pgdata`"", '-o', "`"-p $PgPort -c listen_addresses=localhost`"", '-l', "`"$(Join-Path $Root 'pgdata.log')`"", '-w', 'start' -WindowStyle Hidden -PassThru
    $pg.WaitForExit()
    if ($pg.ExitCode -ne 0) { throw "pg_ctl start failed with $($pg.ExitCode). See $Root\pgdata.log" }
}
$hasDb = & $psql -h localhost -p $PgPort -U postgres -At -c "select 1 from pg_database where datname='vctranslate'"
if ($hasDb -ne '1') { & (Join-Path $PgBin 'createdb.exe') -h localhost -p $PgPort -U postgres vctranslate }
Write-Host "PostgreSQL on port $PgPort, database vctranslate"

# 2. vc-build and platform
$vcBuild = Join-Path $Root 'tools\vc-build.exe'
if (-not (Test-Path $vcBuild)) { dotnet tool install VirtoCommerce.GlobalTool --version $VcBuildVersion --tool-path (Join-Path $Root 'tools') | Out-Null }
$platformDir = Join-Path $Root 'platform'
New-Item -ItemType Directory -Force -Path $platformDir | Out-Null
Push-Location $platformDir
try {
    $fresh = -not (Test-Path 'VirtoCommerce.Platform.Web.dll')
    if ($fresh) { & $vcBuild install -platform -version $PlatformVersion | Out-Null }
    if ($fresh -or $UpdateModules) {
        $running = $false
        try { $null = Invoke-WebRequest "http://localhost:$PlatformPort/health" -UseBasicParsing -TimeoutSec 3; $running = $true } catch { }
        if ($running) { throw 'The platform is running and locks its module files. Run env/stop-platform.ps1 first.' }
        # Catalog 3.1051.0 needs Seo >= 3.1006.0, newer than the stable bundle's Seo
        & $vcBuild install -module @Modules | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'vc-build install -module failed; run it by hand in the platform folder to see why.' }
    }
}
finally { Pop-Location }
Write-Host "Platform $PlatformVersion with modules in $platformDir"

# 3. Start the platform
& (Join-Path $PSScriptRoot 'start-platform.ps1') -Root $Root -PgBin $PgBin -PgPort $PgPort -PlatformPort $PlatformPort

# 4. API key for admin, stored only in the git-ignored env file
$envFile = Join-Path $repo 'spikes\.vc-local.env'
if (-not (Test-Path $envFile)) {
    $key = -join ((1..48) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) })
    $id = [guid]::NewGuid().ToString('N')
    $sql = "insert into ""UserApiKey"" (""Id"",""UserName"",""ApiKey"",""UserId"",""IsActive"",""CreatedDate"",""CreatedBy"") select '$id','admin','$key',""Id"",true,now(),'vcst6666-setup' from ""AspNetUsers"" where ""UserName""='admin'"
    & $psql -h localhost -p $PgPort -U postgres -d vctranslate -q -v ON_ERROR_STOP=1 -c $sql
    "VC_URL=http://localhost:$PlatformPort`nVC_API_KEY=$key" | Out-File -Encoding ascii -FilePath $envFile
    Write-Host "Created API key for admin; written to spikes\.vc-local.env"
}

# 5. Test data
& (Join-Path $repo 'spikes\seed-test-catalog.ps1') -Force
