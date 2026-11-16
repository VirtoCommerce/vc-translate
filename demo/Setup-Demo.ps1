<#
.SYNOPSIS
  Prepares the local platform for the vc-translate demo (VCST-6666). Re-run it before every demo.

.DESCRIPTION
  1. Starts the local platform (env\start-platform.ps1) unless it already runs.
  2. Re-creates the demo catalog "VCST-6666 Translation Test" (spikes\seed-test-catalog.ps1 -Force), so every demo
     starts from the same texts.
  3. Prepares the storefront part: USD currency, store vcst6666-store on the catalog (en-US, de-DE, fr-FR),
     event-based catalog indexing, and a product index that contains the catalog.
  4. Copies the demo workbooks from demo\files to a fresh demo\work folder, where the demo runs.

  Needs the environment from env\setup-local-platform.ps1. Local instances only.

.EXAMPLE
  .\demo\Setup-Demo.ps1
#>
param(
    [string]$PgBin = 'D:\PostgreSQL\bin',
    [switch]$SkipStart
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Connect-Demo.ps1') -Quiet

# 1. platform
if (-not $SkipStart) { & (Join-Path $repo 'env\start-platform.ps1') -PgBin $PgBin }

# /health can answer before the platform's database connections settle: wait until a database-backed call works
$ready = $false
for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
    try { $ready = [bool](Invoke-Demo GET '/api/platform/security/currentuser') } catch { Start-Sleep -Seconds 3 }
}
if (-not $ready) { throw 'The platform answers /health but not API calls after 3 minutes. Check C:\vc-translate-env\platform.log.' }

# 2. catalog
& (Join-Path $repo 'spikes\seed-test-catalog.ps1') -Force | Out-Null
Write-Host 'Catalog vcst6666-test re-created (5 products, en-US source, de-DE and fr-FR targets).'

# 3. storefront
if (-not (@(Invoke-Demo GET '/api/currencies') | Where-Object { $_.code -eq 'USD' })) {
    $null = Invoke-Demo POST '/api/currencies' @{ code = 'USD'; name = 'US dollar'; symbol = '$'; exchangeRate = 1; isPrimary = $true; roundingType = 'Rounding001' }
}
$store = $null
try { $store = Invoke-Demo GET '/api/stores/vcst6666-store' } catch { $store = $null }
if (-not $store) {
    $null = Invoke-Demo POST '/api/stores' @{
        id = 'vcst6666-store'; name = 'VCST-6666 Store'; catalog = 'vcst6666-test'; storeState = 'Open'
        defaultLanguage = 'en-US'; languages = @('en-US', 'de-DE', 'fr-FR'); defaultCurrency = 'USD'; currencies = @('USD')
    }
}
$null = Invoke-Demo POST '/api/platform/settings' @(@{ name = 'Catalog.Search.EventBasedIndexation.Enable'; value = $true })
$null = Invoke-Demo POST '/api/search/indexes/index' @(@{ documentType = 'Product'; deleteExistingIndex = $true })
Write-Host -NoNewline 'Indexing the catalog for the storefront'
$indexed = $false
# right after a cold start the platform is still busy with its own background jobs: allow 10 minutes, and ask for
# the index again every 2 minutes in case the first request was lost
for ($i = 1; $i -le 200 -and -not $indexed; $i++) {
    Start-Sleep -Seconds 3
    Write-Host -NoNewline '.'
    try { $indexed = [bool](Invoke-Storefront 'vcst6666-sku-1043' 'en-US') } catch { $indexed = $false }
    if (-not $indexed -and $i % 40 -eq 0) {
        try { $null = Invoke-Demo POST '/api/search/indexes/index' @(@{ documentType = 'Product'; deleteExistingIndex = $false }) } catch { }
    }
}
Write-Host ''
if (-not $indexed) { throw 'The storefront index has no demo products after 10 minutes. Check C:\vc-translate-env\platform.log.' }
Write-Host 'Storefront ready: store vcst6666-store, products indexed.'

# 4. work folder
$work = Join-Path $PSScriptRoot 'work'
# emptied, not deleted: the presenter's shell is usually inside it
New-Item -ItemType Directory -Force -Path $work | Out-Null
Get-ChildItem $work -Force | Remove-Item -Recurse -Force -Confirm:$false
Copy-Item (Join-Path $PSScriptRoot 'files\*.xlsx') $work
Write-Host "Demo files copied to $work"
Write-Host ''
Write-Host 'Ready. Next, in this folder:'
Write-Host '  . .\demo\Connect-Demo.ps1'
Write-Host '  cd demo\work'
Write-Host '  vc-translate catalogs'
