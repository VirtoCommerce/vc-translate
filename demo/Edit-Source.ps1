<#
.SYNOPSIS
  Changes an English source text after the export, as a catalog manager would in the back office. Used in step 8 of
  the demo (stale rows).

.DESCRIPTION
  Appends " Now with a carrying case." to the en-US QuickReview of SKU-1042. Instead of this script you can make the
  same edit in the back office: open the product Cordless drill 18V (SKU-1042) in the catalog VCST-6666 Translation
  Test and change its English QuickReview description. Use -Undo to restore the text.
#>
param([switch]$Undo)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Connect-Demo.ps1') -Quiet
$suffix = ' Now with a carrying case.'
$product = Invoke-Demo GET '/api/catalog/products/vcst6666-sku-1042?respGroup=ItemInfo,ItemEditorialReviews'
$reviews = @($product.reviews)
$i = [array]::FindIndex($reviews, [Predicate[object]] { param($r) $r.reviewType -eq 'QuickReview' -and $r.languageCode -eq 'en-US' })
if ($i -lt 0) { throw 'SKU-1042 has no en-US QuickReview. Run demo\Setup-Demo.ps1.' }
$old = $reviews[$i].content
$new = if ($Undo) { $old.Replace($suffix, '') } elseif ($old.EndsWith($suffix)) { $old } else { $old + $suffix }
$ops = @(
    @{ op = 'replace'; path = '/id'; value = $product.id },
    @{ op = 'replace'; path = '/variations'; value = $null },  # F8 workaround, see spikes\FINDINGS.md
    @{ op = 'replace'; path = "/reviews/$i/content"; value = $new }
)
$null = Invoke-Demo PATCH '/api/catalog/products/vcst6666-sku-1042' $ops
Write-Host "SKU-1042 QuickReview (en-US) is now: $new"
