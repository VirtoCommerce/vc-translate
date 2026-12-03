<#
.SYNOPSIS
  Seeds a small multilingual test catalog for vc-translate spikes and tests (VCST-6666).

.DESCRIPTION
  Catalog "VCST-6666 Translation Test" (en-US default, de-DE, fr-FR):
    Tools > Power tools > Drills, and Garden (for --exclude-category tests)
  Catalog-level product properties:
    Material  ShortText, multilanguage, single value
    Features  ShortText, multilanguage, multivalue
    Voltage   Number, not multilanguage (BR-5 Skipped case)
  Products:
    SKU-1042    Cordless drill 18V (Drills)   en+de name, en+de FullReview, en QuickReview, Material en+de, Features en x2, Voltage
    SKU-1042-B  variation of SKU-1042, own name only (reviews and properties inherited)
    SKU-1043    Hammer drill (Drills)          en only
    SKU-2001    Impact driver (Power tools)   en only, Material en
    SKU-3001    Garden hose (Garden)          en+fr name

  Uses fixed ids, so it can be re-run: with -Force the catalog is deleted and re-created.
  Local instances only. Reads VC_URL / VC_API_KEY like run-spikes.ps1.
#>
param(
    [string]$Url = $env:VC_URL,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

$envFile = Join-Path $PSScriptRoot '.vc-local.env'
if (Test-Path $envFile) {
    foreach ($line in Get-Content $envFile) {
        if ($line -match '^\s*(VC_URL|VC_API_KEY)\s*=\s*(.+?)\s*$' -and -not [Environment]::GetEnvironmentVariable($Matches[1])) {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
        }
    }
    if (-not $Url) { $Url = $env:VC_URL }
}
if (-not $Url) { throw 'Set $env:VC_URL or pass -Url.' }
$Url = $Url.TrimEnd('/')
$hostName = ([Uri]$Url).Host
if ($hostName -notmatch '^(localhost|127\.0\.0\.1|\[::1\])$' -and $hostName -notmatch '\.(localhost|test)$') { throw "Refusing to seed '$hostName': local instances only." }
if (-not $env:VC_API_KEY) { throw 'Set $env:VC_API_KEY.' }

function Call([string]$Method, [string]$Path, $Body = $null) {
    $p = @{ Method = $Method; Uri = "$Url$Path"; Headers = @{ api_key = $env:VC_API_KEY; Accept = 'application/json' }; UseBasicParsing = $true }
    if ($null -ne $Body) {
        $p['Body'] = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Body -Depth 30 -Compress))
        $p['ContentType'] = 'application/json; charset=utf-8'
    }
    try {
        $r = Invoke-WebRequest @p
        # Decode the raw bytes as UTF-8: Windows PowerShell 5.1 falls back to Latin-1 for .Content
        $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
        if ($text) { return $text | ConvertFrom-Json }
        return $null
    }
    catch {
        $msg = if ($_.ErrorDetails) { $_.ErrorDetails.Message } else { $_.Exception.Message }
        throw "$Method $Path failed: $msg"
    }
}

# Non-ASCII from code points: the file stays ASCII for Windows PowerShell 5.1
function U([string]$s) {
    return $s.Replace('{ae}', [string][char]0xE4).Replace('{oe}', [string][char]0xF6).Replace('{ue}', [string][char]0xFC).Replace('{ss}', [string][char]0xDF).Replace('{e/}', [string][char]0xE9).Replace('{e\}', [string][char]0xE8)
}

$catalogId = 'vcst6666-test'
$existing = $null
try { $existing = Call GET "/api/catalog/catalogs/$catalogId" } catch { $existing = $null }
if ($existing) {
    if (-not $Force) { Write-Host "Catalog $catalogId already exists. Use -Force to delete and re-create it."; return }
    Call DELETE "/api/catalog/catalogs/$catalogId" | Out-Null
    Write-Host "Deleted catalog $catalogId"
}

$null = Call POST '/api/catalog/catalogs' @{
    id = $catalogId; name = 'VCST-6666 Translation Test'; isVirtual = $false
    languages = @(
        @{ catalogId = $catalogId; languageCode = 'en-US'; isDefault = $true; priority = 0 },
        @{ catalogId = $catalogId; languageCode = 'de-DE'; isDefault = $false; priority = 1 },
        @{ catalogId = $catalogId; languageCode = 'fr-FR'; isDefault = $false; priority = 2 }
    )
}
Write-Host "Created catalog $catalogId"

$cats = @(
    @{ id = 'vcst6666-tools';       code = 'tools';       name = 'Tools';       parentId = $null },
    @{ id = 'vcst6666-power-tools'; code = 'power-tools'; name = 'Power tools'; parentId = 'vcst6666-tools' },
    @{ id = 'vcst6666-drills';      code = 'drills';      name = 'Drills';      parentId = 'vcst6666-power-tools' },
    @{ id = 'vcst6666-garden';      code = 'garden';      name = 'Garden';      parentId = $null }
)
foreach ($c in $cats) {
    $body = @{ id = $c.id; catalogId = $catalogId; code = $c.code; name = $c.name; isActive = $true }
    if ($c.parentId) { $body['parentId'] = $c.parentId }
    $null = Call POST '/api/catalog/categories' $body
}
Write-Host "Created $($cats.Count) categories"

$props = @(
    @{ id = 'vcst6666-material'; name = 'Material'; valueType = 'ShortText'; multilanguage = $true;  multivalue = $false },
    @{ id = 'vcst6666-features'; name = 'Features'; valueType = 'ShortText'; multilanguage = $true;  multivalue = $true },
    @{ id = 'vcst6666-voltage';  name = 'Voltage';  valueType = 'Number';    multilanguage = $false; multivalue = $false }
)
foreach ($p in $props) {
    $null = Call POST '/api/catalog/properties' (@{ catalogId = $catalogId; type = 'Product'; dictionary = $false; required = $false } + $p)
}
Write-Host "Created $($props.Count) properties"

# Fixed, increasing value ids: the platform returns values sorted by id, and ids it generates for values saved
# together come back in random order (F10), which would change what Features[1] is on every re-seed
$script:pvCount = 0
function PV([hashtable]$prop, [string]$lang, $value) {
    $script:pvCount++
    $v = @{ id = ('vcst6666-pv-{0:000}' -f $script:pvCount); propertyId = $prop.id; propertyName = $prop.name; valueType = $prop.valueType; value = $value }
    if ($lang) { $v['languageCode'] = $lang }
    return $v
}
function Prop([hashtable]$prop, [array]$values) {
    return @{ id = $prop.id; name = $prop.name; type = 'Product'; valueType = $prop.valueType; multilanguage = $prop.multilanguage; multivalue = $prop.multivalue; values = $values }
}
$mat = $props[0]; $feat = $props[1]; $volt = $props[2]

$products = @(
    @{
        id = 'vcst6666-sku-1042'; code = 'SKU-1042'; name = 'Cordless drill 18V'; categoryId = 'vcst6666-drills'
        localizedName = @{ 'en-US' = 'Cordless drill 18V'; 'de-DE' = 'Akku-Bohrschrauber 18V' }
        reviews = @(
            @{ languageCode = 'en-US'; reviewType = 'FullReview';  content = '<p>Brushless motor, two speeds, <strong>LED</strong> work light.</p>' },
            @{ languageCode = 'de-DE'; reviewType = 'FullReview';  content = (U '<p>B{ue}rstenloser Motor, zwei G{ae}nge, <strong>LED</strong>-Arbeitslicht.</p>') },
            @{ languageCode = 'en-US'; reviewType = 'QuickReview'; content = 'Compact 18V drill for everyday jobs.' }
        )
        properties = @(
            (Prop $mat  @((PV $mat 'en-US' 'Glass-fibre reinforced'), (PV $mat 'de-DE' (U 'Glasfaserverst{ae}rkt')))),
            (Prop $feat @((PV $feat 'en-US' 'Brushless motor'), (PV $feat 'en-US' 'LED work light'))),
            (Prop $volt @((PV $volt $null 18)))
        )
    },
    @{
        id = 'vcst6666-sku-1042-b'; code = 'SKU-1042-B'; name = 'Cordless drill 18V, blue'; categoryId = 'vcst6666-drills'; mainProductId = 'vcst6666-sku-1042'
        localizedName = @{ 'en-US' = 'Cordless drill 18V, blue' }
    },
    @{ id = 'vcst6666-sku-1043'; code = 'SKU-1043'; name = 'Hammer drill 750W'; categoryId = 'vcst6666-drills'
       localizedName = @{ 'en-US' = 'Hammer drill 750W' }
       reviews = @(@{ languageCode = 'en-US'; reviewType = 'FullReview'; content = '<p>750W motor with hammer mode for masonry.</p>' }) },
    @{ id = 'vcst6666-sku-2001'; code = 'SKU-2001'; name = 'Impact driver'; categoryId = 'vcst6666-power-tools'
       properties = @((Prop $mat @((PV $mat 'en-US' 'Aluminium housing')))) },
    @{ id = 'vcst6666-sku-3001'; code = 'SKU-3001'; name = 'Garden hose 25m'; categoryId = 'vcst6666-garden'
       localizedName = @{ 'en-US' = 'Garden hose 25m'; 'fr-FR' = (U 'Tuyau d''arrosage 25m') } }
)
foreach ($p in $products) {
    # LocalizedString is serialized as { "values": { "<lang>": "<text>" } }; a flat dictionary is silently ignored
    if ($p.localizedName) { $p.localizedName = @{ values = $p.localizedName } }
    $body = @{ catalogId = $catalogId; productType = 'Physical'; isActive = $true; isBuyable = $true } + $p
    $null = Call POST '/api/catalog/products' $body
}
Write-Host "Created $($products.Count) products"

# Verify what came back, including the localizedName JSON shape
$check = Call POST '/api/catalog/products/plenty?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews' @($products | ForEach-Object { $_.id })
foreach ($p in @($check)) {
    $vals = @($p.properties | ForEach-Object { $_.values } | Where-Object { $_ }).Count
    Write-Host ("  {0,-11} localizedName={1} reviews={2} propertyValues={3}" -f $p.code, (ConvertTo-Json -InputObject $p.localizedName -Compress -Depth 5), @($p.reviews).Count, $vals)
}
