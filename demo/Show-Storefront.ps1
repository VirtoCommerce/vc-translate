<#
.SYNOPSIS
  Shows a product as the storefront sees it (xAPI), for one language. Used in step 7 of the demo.

.EXAMPLE
  .\demo\Show-Storefront.ps1 -Sku SKU-1043 -Culture de-DE
#>
param(
    [string]$Sku = 'SKU-1043',
    [string]$Culture = 'de-DE'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Connect-Demo.ps1') -Quiet
$product = Invoke-Storefront ('vcst6666-' + $Sku.ToLowerInvariant()) $Culture
if (-not $product) { throw "$Sku isn't in the storefront index. Run demo\Setup-Demo.ps1." }
Write-Host "$($product.code) in $Culture (storefront)"
Write-Host "  name: $($product.name)"
foreach ($d in @($product.descriptions)) { Write-Host "  $($d.reviewType) [$($d.languageCode)]: $($d.content)" }
