<#
.SYNOPSIS
  Points vc-translate at the local demo platform: sets $env:VC_URL and $env:VC_API_KEY in this PowerShell session.

.DESCRIPTION
  Dot-source it, so the variables stay in your session:

      . .\demo\Connect-Demo.ps1

  The values come from spikes\.vc-local.env, which env\setup-local-platform.ps1 writes (git-ignored). The key is
  never printed. Also defines Invoke-Demo (REST call) and Invoke-Storefront (xAPI GraphQL) for the other demo scripts.
  Local instances only.
#>
param([switch]$Quiet)
# show umlauts correctly in the console (Windows PowerShell 5.1 defaults to the OEM code page)
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
$envFile = Join-Path (Split-Path $PSScriptRoot -Parent) 'spikes\.vc-local.env'
if (-not (Test-Path $envFile)) { throw "No $envFile. Run env\setup-local-platform.ps1 first." }
foreach ($line in Get-Content $envFile) {
    if ($line -match '^\s*(VC_URL|VC_API_KEY)\s*=\s*(.+?)\s*$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] }
}
$hostName = ([Uri]$env:VC_URL).Host
if ($hostName -notmatch '^(localhost|127\.0\.0\.1|\[::1\])$') { throw "Refusing to run the demo against '$hostName': local instances only." }
$DemoUrl = $env:VC_URL.TrimEnd('/')

function Invoke-Demo([string]$Method, [string]$Path, $Body = $null) {
    $p = @{ Method = $Method; Uri = "$DemoUrl$Path"; Headers = @{ api_key = $env:VC_API_KEY; Accept = 'application/json' }; UseBasicParsing = $true }
    if ($null -ne $Body) {
        $p['Body'] = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Body -Depth 30 -Compress))
        $p['ContentType'] = 'application/json; charset=utf-8'
    }
    try {
        $r = Invoke-WebRequest @p
        # decode as UTF-8: Windows PowerShell 5.1 falls back to Latin-1 for .Content
        $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
        if ($text) { return $text | ConvertFrom-Json }
        return $null
    }
    catch {
        $msg = if ($_.ErrorDetails) { $_.ErrorDetails.Message } else { $_.Exception.Message }
        throw "$Method $Path failed: $msg"
    }
}

# The storefront's view of a product. Anonymous, like a shop page. xAPI rejects "charset" in the content type (F11).
function Invoke-Storefront([string]$ProductId, [string]$Culture) {
    $query = 'query($id:String!,$store:String!,$culture:String){product(id:$id,storeId:$store,cultureName:$culture){code name descriptions{reviewType languageCode content}}}'
    $body = ConvertTo-Json -Depth 5 -Compress @{ query = $query; variables = @{ id = $ProductId; store = 'vcst6666-store'; culture = $Culture } }
    $r = Invoke-WebRequest -Method Post -Uri "$DemoUrl/graphql" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'application/json' -UseBasicParsing
    $result = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray()) | ConvertFrom-Json
    if ($result.errors) { throw "xAPI: $($result.errors[0].message)" }
    return $result.data.product
}

if (-not $Quiet) { Write-Host "vc-translate now uses $DemoUrl (VC_URL and VC_API_KEY are set in this session)." }
