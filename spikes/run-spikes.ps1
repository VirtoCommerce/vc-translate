<#
.SYNOPSIS
  VCST-6666 Phase 0 API spikes (S1-S4) against a LOCAL Virto Commerce platform.

.DESCRIPTION
  Read-only by default (S4, S2, S3). With -AllowWrites it also runs S1, which writes
  "SPIKE" test values to ONE product of the demo catalog and restores the original
  values right after each step. A full JSON snapshot of the product is saved first,
  so it can be restored by hand if a step fails half-way.

  Results go to spikes/results/<timestamp>/ : raw JSON per call plus summary.md.

  Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Url
  Platform URL. Defaults to $env:VC_URL. Local instances only (localhost, 127.0.0.1, *.localhost, *.test).

.EXAMPLE
  $env:VC_URL = 'http://localhost:10645'; $env:VC_API_KEY = '<test key>'
  ./spikes/run-spikes.ps1                 # read-only spikes
  ./spikes/run-spikes.ps1 -AllowWrites    # + S1 write spikes (restores values)
  ./spikes/run-spikes.ps1 -AllowWrites -ConfirmF1   # + reproduce the F1 data-loss in the language PATCH endpoint
#>
param(
    [string]$Url = $env:VC_URL,
    [string]$CatalogName = 'B2B Demo Catalog',
    [string]$CategoryName = 'Car, SUV and Van',
    [switch]$AllowWrites,
    [switch]$ConfirmF1
)

$ErrorActionPreference = 'Stop'

# Optional git-ignored file with VC_URL=... and VC_API_KEY=... lines (environment variables win)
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
if ($hostName -notmatch '^(localhost|127\.0\.0\.1|\[::1\])$' -and $hostName -notmatch '\.(localhost|test)$') {
    throw "Refusing to run against '$hostName': spikes are for a local instance only."
}
$ApiKey = $env:VC_API_KEY
if (-not $ApiKey) { throw 'Set $env:VC_API_KEY to a test API key of the local instance.' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $PSScriptRoot "results\$stamp"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$summary = New-Object System.Collections.Generic.List[string]

function Note([string]$line) { $summary.Add($line); Write-Host $line }
function Save([string]$name, $obj) {
    ConvertTo-Json -InputObject $obj -Depth 40 | Out-File -Encoding utf8 -FilePath (Join-Path $out "$name.json")
}

function Call {
    param([string]$Method, [string]$Path, $Body = $null, [switch]$NoKey)
    $headers = @{ Accept = 'application/json' }
    if (-not $NoKey) { $headers['api_key'] = $ApiKey }
    $p = @{ Method = $Method; Uri = "$Url$Path"; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) {
        if ($Body -is [string]) { $json = $Body } else { $json = ConvertTo-Json -InputObject $Body -Depth 40 -Compress }
        $p['Body'] = [Text.Encoding]::UTF8.GetBytes($json)
        $p['ContentType'] = 'application/json; charset=utf-8'
    }
    try {
        $r = Invoke-WebRequest @p
        # Decode the raw bytes as UTF-8: Windows PowerShell 5.1 falls back to Latin-1 for .Content
        $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
        $parsed = $null
        if ($text) { $parsed = $text | ConvertFrom-Json }
        return [pscustomobject]@{ Status = [int]$r.StatusCode; Body = $parsed; Raw = $text }
    }
    catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        $raw = $null
        if ($_.ErrorDetails) { $raw = $_.ErrorDetails.Message }
        return [pscustomobject]@{ Status = $code; Body = $null; Raw = $raw }
    }
}

function Get-Product([string]$id, [string]$group = 'ItemInfo,ItemProperties,ItemEditorialReviews,Outlines') {
    $r = Call POST "/api/catalog/products/plenty?respGroup=$group" @($id)
    if ($r.Status -ne 200) { throw "plenty for $id failed: HTTP $($r.Status) $($r.Raw)" }
    return @($r.Body)[0]
}

function LocalizedNameOf($product, [string]$lang) {
    if ($null -eq $product.localizedName) { return $null }
    $v = $product.localizedName.$lang
    if ($null -eq $v -and $product.localizedName.values) { $v = $product.localizedName.values.$lang }
    return $v
}

Note "# VCST-6666 Phase 0 spikes - $stamp"
Note "Platform: $Url"
Note ''

# ---------------------------------------------------------------- S4 auth
Note '## S4 - API key auth and permissions'
$me = Call GET '/api/platform/security/currentuser'
$anon = Call GET '/api/platform/security/currentuser' -NoKey
Save 's4-currentuser' $me.Body
Note "- currentuser with api_key header: HTTP $($me.Status); without key: HTTP $($anon.Status)"
if ($me.Status -ne 200) { throw "API key not accepted (HTTP $($me.Status)). Body: $($me.Raw)" }
$perms = @($me.Body.permissions)
Note "- user: $($me.Body.userName); isAdministrator: $($me.Body.isAdministrator); permissions listed: $($perms.Count)"
foreach ($perm in 'catalog:read', 'catalog:update') { Note "- lists ``$perm``: $($perms -contains $perm)" }
Note '- note: administrators get every permission implicitly; the probe must treat isAdministrator=true as allowed.'
Note ''

# ---------------------------------------------------------------- catalog
$cats = Call POST '/api/catalog/catalogs/search' @{ take = 100 }
Save 'catalogs' $cats.Body
$catalog = @($cats.Body.results) | Where-Object { $_.name -eq $CatalogName } | Select-Object -First 1
if (-not $catalog) { throw "Catalog '$CatalogName' not found. Found: $((@($cats.Body.results) | ForEach-Object name) -join ', ')" }
$langs = @($catalog.languages)
$default = ($langs | Where-Object { $_.isDefault } | Select-Object -First 1).languageCode
$targets = @($langs | Where-Object { -not $_.isDefault } | ForEach-Object { $_.languageCode })
Note "## Catalog"
Note "- $($catalog.name) ($($catalog.id)); default $default; others: $($targets -join ', ')"
Note ''
$target = if ($targets -contains 'de-DE') { 'de-DE' } else { $targets | Select-Object -First 1 }
if (-not $target) { Note '- WARNING: catalog has no non-default language; S1 will be skipped.' }

# ---------------------------------------------------------------- S2 selection
Note '## S2 - listentries selection and paging'
$catSearch = Call POST '/api/catalog/listentries' @{ catalogId = $catalog.id; keyword = $CategoryName; objectType = 'Category'; searchInChildren = $true; take = 20 }
$category = @($catSearch.Body.results) | Where-Object { $_.name -eq $CategoryName } | Select-Object -First 1
if (-not $category) { throw "Category '$CategoryName' not found via listentries (HTTP $($catSearch.Status))." }
Note "- category: $($category.name) ($($category.id))"

$variants = [ordered]@{
    'direct'                  = @{ searchInChildren = $false; searchInVariations = $false }
    'children'                = @{ searchInChildren = $true; searchInVariations = $false }
    'children+variations'     = @{ searchInChildren = $true; searchInVariations = $true }
}
$selection = @{}
foreach ($k in $variants.Keys) {
    $crit = @{ catalogId = $catalog.id; categoryIds = @($category.id); objectType = 'CatalogProduct'; take = 200; sort = 'id' } + $variants[$k]
    $r = Call POST '/api/catalog/listentries' $crit
    Save "s2-$k" $r.Body
    $rows = @($r.Body.results)
    $selection[$k] = $rows
    $types = ($rows | Group-Object type | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', '
    Note "- ${k}: HTTP $($r.Status), totalCount $($r.Body.totalCount), returned $($rows.Count) ($types)"
}

# paging stability: take 5 at a time, sorted by id
$all = @(); $skip = 0
do {
    $crit = @{ catalogId = $catalog.id; categoryIds = @($category.id); objectType = 'CatalogProduct'; searchInChildren = $true; searchInVariations = $true; take = 5; skip = $skip; sort = 'id' }
    $page = @((Call POST '/api/catalog/listentries' $crit).Body.results)
    $all += $page; $skip += 5
} while ($page.Count -eq 5 -and $skip -lt 1000)
$dupes = @($all | Group-Object id | Where-Object Count -gt 1).Count
Note "- paging by 5 (sort=id): $($all.Count) rows, $dupes duplicate ids, matches single page: $($all.Count -eq $selection['children+variations'].Count)"

# SKU lookup
$someCodes = @($selection['children'] | Select-Object -First 2 | ForEach-Object code)
$byCodes = Call POST "/api/catalog/$($catalog.id)/products-by-codes?responseGroup=ItemInfo" (@($someCodes) + 'NO-SUCH-SKU-VCST6666')
Save 's2-products-by-codes' $byCodes.Body
Note "- products-by-codes [$($someCodes -join ', '), NO-SUCH-SKU-VCST6666]: HTTP $($byCodes.Status), returned $(@($byCodes.Body).Count) products (unknown codes are silently dropped if 2)"
Note ''

# ---------------------------------------------------------------- S3 response groups / inheritance
Note '## S3 - response groups and inherited values'
$ids = @($selection['children+variations'] | ForEach-Object id)
$full = Call POST '/api/catalog/products/plenty?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews,Outlines' $ids
Save 's3-plenty' $full.Body
$products = @($full.Body)
$variations = @($products | Where-Object { $_.mainProductId })
Note "- plenty with ItemInfo,ItemProperties,ItemEditorialReviews,Outlines: HTTP $($full.Status), $($products.Count) products, $($variations.Count) variations"
Note "- localizedName shape: $((($products | Where-Object localizedName | Select-Object -First 1).localizedName | ConvertTo-Json -Compress -Depth 5))"
foreach ($v in ($variations | Select-Object -First 3)) {
    $inhRev = @($v.reviews | Where-Object { $_.isInherited }).Count
    $inhVal = @($v.properties | ForEach-Object { $_.values } | Where-Object { $_.isInherited }).Count
    $inhProp = @($v.properties | Where-Object { $_.isInherited }).Count
    Note "- variation $($v.code): reviews $(@($v.reviews).Count) (isInherited $inhRev); properties $(@($v.properties).Count) (isInherited $inhProp); values isInherited $inhVal"
}
$ml = @($products | ForEach-Object { $_.properties } | Where-Object { $_.multilanguage -and -not $_.dictionary })
Note "- multilanguage non-dictionary product properties found: $((@($ml | ForEach-Object name) | Sort-Object -Unique) -join ', ')"
Note "- outlines present: $(@($products | Where-Object { @($_.outlines).Count -gt 0 }).Count) of $($products.Count)"
Note ''

# ---------------------------------------------------------------- S1 writes
if (-not $AllowWrites -or -not $target) {
    Note '## S1 - skipped (run with -AllowWrites)'
}
else {
    Note "## S1 - JSON Patch write paths (target language $target)"
    $main = $products | Where-Object { -not $_.mainProductId -and @($_.reviews).Count -gt 0 } | Select-Object -First 1
    if (-not $main) { $main = $products | Where-Object { -not $_.mainProductId } | Select-Object -First 1 }
    $id = $main.id
    Save 's1-snapshot-full' (Get-Product $id 'Full')
    Note "- product $($main.code) ($id); full snapshot saved to s1-snapshot-full.json"
    # non-ASCII built from code points so the script file stays ASCII (PowerShell 5.1 reads BOM-less files as ANSI)
    $spike = "SPIKE Pr$([char]0xFC)fung $([char]0xE4)$([char]0xF6)$([char]0xFC) $([char]0xDF) $stamp"

    function Docs { $l = New-Object System.Collections.ArrayList; foreach ($d in $args) { [void]$l.Add(@($d)) }; return , $l }

    # Saving a main product together with its loaded variations fails with 500 (duplicate PK_Item), so every
    # document first sets /variations to null: the save then leaves the variation rows alone.
    function Patch1([string]$label, $ops) {
        $doc = @(@{ op = 'replace'; path = '/id'; value = $id }, @{ op = 'replace'; path = '/variations'; value = $null }) + @($ops)
        $r = Call PATCH '/api/catalog/products' (Docs $doc)
        Note "  - $label -> HTTP $($r.Status) $(if ($r.Status -ge 400) { $r.Raw })"
        return $r
    }

    # S1a localizedName
    $before = LocalizedNameOf (Get-Product $id) $target
    $winner = $null
    foreach ($path in "/localizedName/values/$target", "/localizedName/$target") {
        $r = Patch1 "add $path" @(@{ op = 'add'; path = $path; value = $spike })
        $after = LocalizedNameOf (Get-Product $id) $target
        $ok = ($r.Status -lt 400 -and $after -eq $spike)
        Note "    read back: '$after' -> works: $ok"
        if ($ok) { $winner = $path; break }
    }
    if ($winner) {
        if ($null -eq $before) { $null = Patch1 "remove $winner" @(@{ op = 'remove'; path = $winner }) }
        else { $null = Patch1 "restore $winner" @(@{ op = 'replace'; path = $winner; value = $before }) }
        Note "    restored: $((LocalizedNameOf (Get-Product $id) $target) -eq $before)"
    }
    else {
        Note '    no per-language path worked; candidate fallback: replace /localizedName as a whole object.'
    }

    # S1b reviews
    $p = Get-Product $id
    $reviewType = (@($p.reviews) | Select-Object -First 1).reviewType
    if (-not $reviewType) { $reviewType = 'FullReview' }
    $n = @($p.reviews).Count
    $null = Patch1 'add /reviews/-' @(@{ op = 'add'; path = '/reviews/-'; value = @{ languageCode = $target; reviewType = $reviewType; content = "<p>$spike</p>" } })
    $p = Get-Product $id
    $idx = -1; $i = 0
    foreach ($rv in @($p.reviews)) { if ($rv.content -eq "<p>$spike</p>") { $idx = $i }; $i++ }
    Note "    added review found at index $idx (count $n -> $(@($p.reviews).Count))"
    if ($idx -ge 0) {
        $null = Patch1 "replace /reviews/$idx/content" @(@{ op = 'replace'; path = "/reviews/$idx/content"; value = "<p>$spike v2</p>" })
        $p = Get-Product $id
        Note "    content replaced: $((@($p.reviews)[$idx]).content -eq "<p>$spike v2</p>")"
        $null = Patch1 "remove /reviews/$idx" @(@{ op = 'remove'; path = "/reviews/$idx" })
        $p = Get-Product $id
        Note "    removed (review deleted on save): $(@($p.reviews | Where-Object { $_.content -like '*SPIKE*' }).Count -eq 0); count now $(@($p.reviews).Count) (was $n)"
    }

    # S1c properties: replace the whole values list, keeping other languages
    $p = Get-Product $id
    $pi = -1; $i = 0
    # property-level isInherited is true for every catalog-level property; ownership is decided per value
    foreach ($pr in @($p.properties)) { if ($pi -lt 0 -and $pr.multilanguage -and -not $pr.dictionary -and -not $pr.multivalue -and @($pr.values | Where-Object { -not $_.isInherited }).Count -gt 0) { $pi = $i }; $i++ }
    if ($pi -lt 0) {
        Note '    no owned single-value multilanguage property on this product; S1c skipped.'
    }
    else {
        $prop = @($p.properties)[$pi]
        $orig = @($prop.values)
        $tmpl = $orig | Select-Object -First 1
        $newVal = @{ propertyId = $tmpl.propertyId; propertyName = $tmpl.propertyName; valueType = $tmpl.valueType; languageCode = $target; value = $spike }
        $merged = @($orig | Where-Object { $_.languageCode -ne $target }) + $newVal
        $null = Patch1 "replace /properties/$pi/values ($($prop.name))" @(@{ op = 'replace'; path = "/properties/$pi/values"; value = $merged })
        $p2 = Get-Product $id
        $vals = @((@($p2.properties) | Where-Object { $_.id -eq $prop.id }).values)
        Note "    after: $(($vals | ForEach-Object { "$($_.languageCode)=$($_.value)" }) -join ' | ')"
        Note "    target set: $(@($vals | Where-Object { $_.languageCode -eq $target -and $_.value -eq $spike }).Count -eq 1); source kept: $(@($vals | Where-Object { $_.languageCode -eq $default }).Count -ge 1)"
        $pi2 = [array]::IndexOf(@($p2.properties | ForEach-Object id), $prop.id)
        $null = Patch1 "restore /properties/$pi2/values" @(@{ op = 'replace'; path = "/properties/$pi2/values"; value = $orig })
        $p3 = Get-Product $id
        $restored = @((@($p3.properties) | Where-Object { $_.id -eq $prop.id }).values)
        Note "    restored: $(($restored | ForEach-Object { "$($_.languageCode)=$($_.value)" }) -join ' | ')"

    }

    if ($ConfirmF1) {
        # The language endpoint has no /variations workaround, so use a product without variations.
        $withVariations = @($products | Where-Object { $_.mainProductId } | ForEach-Object { $_.mainProductId })
        $f1 = $products | Where-Object { -not $_.mainProductId -and $withVariations -notcontains $_.id -and @($_.properties | Where-Object { $_.multilanguage -and -not $_.dictionary -and -not $_.multivalue -and @($_.values | Where-Object { -not $_.isInherited }).Count -gt 0 }).Count -gt 0 } | Select-Object -First 1
        if (-not $f1) { Note '  - F1: no product without variations that owns a multilanguage value; skipped.' }
        else {
            $saveId = $id; $id = $f1.id
            $fp = Get-Product $id
            $fprop = @($fp.properties) | Where-Object { $_.multilanguage -and -not $_.dictionary -and -not $_.multivalue -and @($_.values | Where-Object { -not $_.isInherited }).Count -gt 0 } | Select-Object -First 1
            $forig = @($fprop.values)
            $r = Call PATCH "/api/catalog/products/$id/$target" @{ $fprop.name = $spike }
            $pf = Get-Product $id
            $fv = @((@($pf.properties) | Where-Object { $_.id -eq $fprop.id }).values)
            Note "  - F1 on $($f1.code).$($fprop.name): before $(($forig | ForEach-Object { "$($_.languageCode)=$($_.value)" }) -join ' | ')"
            Note "    PATCH /api/catalog/products/{id}/$target -> HTTP $($r.Status); after: $(($fv | ForEach-Object { "$($_.languageCode)=$($_.value)" }) -join ' | ')"
            Note "    F1 confirmed (other languages removed): $(@($fv | Where-Object { $_.languageCode -ne $target }).Count -eq 0)"
            $pi3 = [array]::IndexOf(@($pf.properties | ForEach-Object id), $fprop.id)
            $null = Patch1 "restore after F1 /properties/$pi3/values" @(@{ op = 'replace'; path = "/properties/$pi3/values"; value = $forig })
            $pr = Get-Product $id
            Note "    restored: $((@((@($pr.properties) | Where-Object { $_.id -eq $fprop.id }).values) | ForEach-Object { "$($_.languageCode)=$($_.value)" }) -join ' | ')"
            $id = $saveId
        }
    }

    # S1d bulk atomicity: one real product + one unknown id
    $nameValuePath = if ($winner) { $winner } else { "/localizedName/values/$target" }
    $docA = @(@{ op = 'replace'; path = '/id'; value = $id }, @{ op = 'add'; path = $nameValuePath; value = $spike })
    $docB = @(@{ op = 'replace'; path = '/id'; value = 'no-such-product-vcst6666' }, @{ op = 'replace'; path = '/name'; value = 'x' })
    $r = Call PATCH '/api/catalog/products' (Docs $docA $docB)
    $after = LocalizedNameOf (Get-Product $id) $target
    Note "  - bulk with one unknown id -> HTTP $($r.Status); valid product changed anyway: $($after -eq $spike)"
    if ($after -eq $spike) {
        if ($null -eq $before) { $null = Patch1 'cleanup' @(@{ op = 'remove'; path = $nameValuePath }) }
        else { $null = Patch1 'cleanup' @(@{ op = 'replace'; path = $nameValuePath; value = $before }) }
    }

    $final = Get-Product $id 'Full'
    Save 's1-final-full' $final
    Note '- compare s1-snapshot-full.json with s1-final-full.json to confirm nothing was left behind (modifiedDate will differ).'
}

$summary | Out-File -Encoding utf8 -FilePath (Join-Path $out 'summary.md')
Write-Host ''
Write-Host "Summary written to $out\summary.md"
