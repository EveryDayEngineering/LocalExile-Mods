<#
.SYNOPSIS
  Generates the static v1 releases.json snapshot (releases metadata + mod icon SHA-256 hashes)
  so Waypoint can browse LocalExile-Mods over CDN with zero GitHub REST API calls.
.DESCRIPTION
  Fetches repository identity and published stable releases from GitHub's REST API (or reads
  local JSON fixtures via -RepoJson and -ReleasesJson for offline testing), validates every
  entry against Waypoint's ModRepository.ParseReleaseIndex contract, hashes valid mods/*/icon.png
  files, and writes releases.json deterministically (UTF-8 without BOM, LF endings).

  If the existing output file already matches everything except generatedUtc, the file is left
  untouched so scheduled runs never produce timestamp-only commits.
#>
param(
    [string]$Repository = $(if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'LocalExile/LocalExile-Mods' }),
    [string]$Root = $(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$Output = '',
    [string]$Token = $(if ($env:GH_TOKEN) { $env:GH_TOKEN } elseif ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } else { '' }),
    [string]$RepoJson = '',
    [string]$ReleasesJson = '',
    [string]$GeneratedUtc = '',
    [int]$MaxPages = 50,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

if ($MaxPages -lt 1) {
    throw "MaxPages must be at least 1 (got $MaxPages)."
}

if (-not $Output) {
    $Output = Join-Path $Root 'releases.json'
}

if ($GeneratedUtc) {
    $parsedGeneratedUtc = [DateTimeOffset]::MinValue
    if (-not [DateTimeOffset]::TryParse($GeneratedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsedGeneratedUtc)) {
        throw "Invalid -GeneratedUtc timestamp '$GeneratedUtc'."
    }
    $timestamp = $parsedGeneratedUtc.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
} else {
    $timestamp = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
}

$maxIconBytes = 1024 * 1024
$maxIconSide = 1024
$maxNotesLength = 4096
$maxReleases = 10000

function Quote([string]$text) {
    if ($null -eq $text) { $text = '' }
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    foreach ($c in $text.ToCharArray()) {
        switch ($c) {
            '"'  { [void]$sb.Append('\"') }
            '\'  { [void]$sb.Append('\\') }
            "`b" { [void]$sb.Append('\b') }
            "`f" { [void]$sb.Append('\f') }
            "`n" { [void]$sb.Append('\n') }
            "`r" { [void]$sb.Append('\r') }
            "`t" { [void]$sb.Append('\t') }
            default {
                $code = [int]$c
                if ($code -lt 32) { [void]$sb.Append(('\u{0:x4}' -f $code)) }
                else { [void]$sb.Append($c) }
            }
        }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function IsValidSlot([string]$id) {
    if ([string]::IsNullOrEmpty($id)) { return $false }
    if ($id -cnotmatch '\A[a-z0-9][a-z0-9_.-]{0,127}\z') { return $false }
    if ($id.EndsWith('.') -or $id.Contains('..') -or $id -ieq 'mod-state.txt') { return $false }
    if ($id -imatch '\A(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|\z)') { return $false }
    return $true
}

function IsValidPngIcon([byte[]]$bytes) {
    if ($bytes.Length -lt 24 -or $bytes.Length -gt $maxIconBytes) { return $false }
    $header = @(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52)
    for ($i = 0; $i -lt $header.Length; $i++) {
        if ($bytes[$i] -ne $header[$i]) { return $false }
    }
    $width = ([uint32]$bytes[16] -shl 24) -bor ([uint32]$bytes[17] -shl 16) -bor ([uint32]$bytes[18] -shl 8) -bor [uint32]$bytes[19]
    $height = ([uint32]$bytes[20] -shl 24) -bor ([uint32]$bytes[21] -shl 16) -bor ([uint32]$bytes[22] -shl 8) -bor [uint32]$bytes[23]
    return ($width -gt 0 -and $width -le $maxIconSide -and $height -gt 0 -and $height -le $maxIconSide)
}

function Sha256Hex([byte[]]$bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($bytes)
        return ([System.BitConverter]::ToString($hash).Replace('-', '').ToLowerInvariant())
    } finally {
        $sha.Dispose()
    }
}

function Get-GitHubJson {
    param(
        [System.Net.Http.HttpClient]$Client,
        [string]$Url,
        [int]$MaxAttempts = 3
    )
    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        $response = $null
        try {
            $response = $Client.GetAsync($Url).GetAwaiter().GetResult()
            $statusCode = [int]$response.StatusCode
            if (-not $response.IsSuccessStatusCode) {
                $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                $isTransient = ($statusCode -eq 429 -or $statusCode -ge 500)
                if ($isTransient -and $attempt -lt $MaxAttempts) {
                    $delaySeconds = [Math]::Min(30, 2 * $attempt)
                    if ($null -ne $response.Headers.RetryAfter -and $null -ne $response.Headers.RetryAfter.Delta) {
                        $retrySec = [int][Math]::Ceiling($response.Headers.RetryAfter.Delta.TotalSeconds)
                        if ($retrySec -gt 0 -and $retrySec -le 30) { $delaySeconds = $retrySec }
                    }
                    Write-Warning "Transient GitHub API error ($statusCode $($response.ReasonPhrase)) for ${Url}; retrying in ${delaySeconds}s (attempt $attempt/$MaxAttempts)..."
                    Start-Sleep -Seconds $delaySeconds
                    continue
                }
                throw "GitHub API request failed ($statusCode $($response.ReasonPhrase)) for ${Url}: $body"
            }
            $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $hasNext = $false
            $linkValues = $null
            if ($response.Headers.TryGetValues('Link', [ref]$linkValues)) {
                foreach ($link in $linkValues) {
                    if ($link -imatch ';\s*rel="?next"?(?:\s|,|$)') { $hasNext = $true; break }
                }
            }
            return [pscustomobject]@{
                Content = $content
                HasNext = $hasNext
            }
        } catch [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] {
            if ($attempt -lt $MaxAttempts) {
                $delaySeconds = 2 * $attempt
                Write-Warning "Transient network error for ${Url}: $($_.Exception.Message); retrying in ${delaySeconds}s (attempt $attempt/$MaxAttempts)..."
                Start-Sleep -Seconds $delaySeconds
                continue
            }
            throw
        } finally {
            if ($null -ne $response) { $response.Dispose() }
        }
    }
}

function Add-ReleasePage([string]$json, [System.Collections.Generic.List[object]]$releases) {
    if ($json -notmatch '^\s*\[') { throw 'Expected an array of GitHub releases.' }
    # PowerShell can unwrap a one-item array. foreach handles both a scalar and an array.
    foreach ($item in ($json | ConvertFrom-Json)) {
        if ($null -ne $item) { $releases.Add($item) }
    }
}

function TryStripGeneratedUtc([string]$jsonText) {
    $timestampMatches = [regex]::Matches($jsonText, '(?m)^  "generatedUtc": "([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?:Z|[+-][0-9]{2}:[0-9]{2}))"(?=,?\n)')
    if ($timestampMatches.Count -ne 1) { return $null }
    $m = $timestampMatches[0]
    $parsed = [DateTimeOffset]::MinValue
    if (-not [DateTimeOffset]::TryParse($m.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $null
    }
    return $jsonText.Substring(0, $m.Index) + '  "generatedUtc": "<TIMESTAMP>"' + $jsonText.Substring($m.Index + $m.Length)
}

$httpClient = $null
try {
    if (-not $RepoJson -or -not $ReleasesJson) {
        if ($PSVersionTable.PSVersion.Major -lt 6) {
            Add-Type -AssemblyName System.Net.Http
        }
        $httpClient = New-Object System.Net.Http.HttpClient
        $httpClient.Timeout = [TimeSpan]::FromSeconds(60)
        $httpClient.DefaultRequestHeaders.UserAgent.ParseAdd('LocalExile-Mods-ReleaseIndex/1')
        $httpClient.DefaultRequestHeaders.Accept.ParseAdd('application/vnd.github+json')
        $httpClient.DefaultRequestHeaders.Add('X-GitHub-Api-Version', '2022-11-28')
        if ($Token) {
            $httpClient.DefaultRequestHeaders.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $Token)
        }
    }

    if ($RepoJson) {
        $repoRaw = [IO.File]::ReadAllText($RepoJson, [System.Text.Encoding]::UTF8)
    } else {
        $repoRaw = (Get-GitHubJson -Client $httpClient -Url "https://api.github.com/repos/$Repository").Content
    }
    $repo = $repoRaw | ConvertFrom-Json

    if ($null -eq $repo -or $repo.private -isnot [bool] -or $repo.private -ne $false) {
        throw "Repository '$Repository' is private or returned invalid metadata."
    }
    $repoName = [string]$repo.full_name
    $repoId = [long]$repo.id
    $ownerId = [long]$repo.owner.id
    $ownerLogin = [string]$repo.owner.login
    if (-not $repoName -or $repoId -le 0 -or $ownerId -le 0 -or $repoName -notmatch '\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}\z') {
        throw "Repository metadata failed validation (full_name='$repoName', id=$repoId, owner.id=$ownerId)."
    }
    if (-not [StringComparer]::Ordinal.Equals($repoName.Split('/')[0], $ownerLogin)) {
        throw "Repository owner mismatch: full_name='$repoName', owner.login='$ownerLogin'."
    }

    $rawReleases = New-Object System.Collections.Generic.List[object]
    if ($ReleasesJson) {
        Add-ReleasePage ([IO.File]::ReadAllText($ReleasesJson, [System.Text.Encoding]::UTF8)) $rawReleases
    } else {
        for ($page = 1; $page -le $MaxPages; $page++) {
            $url = "https://api.github.com/repos/$repoName/releases?per_page=100&page=$page"
            $res = Get-GitHubJson -Client $httpClient -Url $url
            Add-ReleasePage $res.Content $rawReleases
            if (-not $res.HasNext) { break }
            if ($page -eq $MaxPages) {
                throw "Repository '$repoName' exceeded MaxPages ($MaxPages) of releases; refusing to publish a partial snapshot."
            }
        }
    }

    $seenKeys = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $parsedReleases = New-Object System.Collections.Generic.List[object]

    foreach ($rel in $rawReleases) {
        if ($rel.draft -eq $true -or $rel.prerelease -eq $true) { continue }
        $tag = if ($null -ne $rel.tag_name) { [string]$rel.tag_name } else { '' }
        if ($tag -cnotmatch '\A([a-z0-9][a-z0-9_.-]{0,127})-v([0-9]{1,9})\.([0-9]{1,9})\.([0-9]{1,9})\z') { continue }
        $id = $Matches[1]
        if (-not (IsValidSlot $id)) { continue }
        $major = [int]$Matches[2]
        $minor = [int]$Matches[3]
        $patch = [int]$Matches[4]
        $versionText = "$major.$minor.$patch"
        $expectedTag = "$id-v$versionText"
        if (-not [StringComparer]::Ordinal.Equals($tag, $expectedTag)) { continue }

        $zipName = "$id-$versionText.zip"
        $assets = @()
        if ($null -ne $rel.assets) { $assets = @($rel.assets) }
        $zipAsset = $null
        $hashAsset = $null
        foreach ($a in $assets) {
            $name = if ($null -ne $a.name) { [string]$a.name } else { '' }
            if ($null -eq $zipAsset -and [StringComparer]::Ordinal.Equals($name, $zipName)) { $zipAsset = $a }
            elseif ($null -eq $hashAsset -and [StringComparer]::Ordinal.Equals($name, "$zipName.sha256")) { $hashAsset = $a }
        }
        if ($null -eq $zipAsset -or [string]::IsNullOrEmpty([string]$zipAsset.browser_download_url)) { continue }

        $releaseId = if ($null -ne $rel.id) { [long]$rel.id } else { 0L }
        $assetId = if ($null -ne $zipAsset.id) { [long]$zipAsset.id } else { 0L }
        $hashAssetId = if ($null -ne $hashAsset -and $null -ne $hashAsset.id -and -not [string]::IsNullOrEmpty([string]$hashAsset.browser_download_url)) { [long]$hashAsset.id } else { 0L }
        if ($releaseId -le 0 -or $assetId -le 0) { continue }

        $sha256 = $null
        if ($null -ne $zipAsset.digest) {
            $digestText = [string]$zipAsset.digest
            if ($digestText -match '\Asha256:([0-9a-fA-F]{64})\z') {
                $sha256 = $Matches[1].ToLowerInvariant()
            }
        }
        if (-not $sha256 -and $hashAssetId -le 0) { continue }

        $dedupKey = "$id|$major.$minor.$patch"
        if (-not $seenKeys.Add($dedupKey)) { continue }

        $zipBytes = if ($null -ne $zipAsset.size -and [long]$zipAsset.size -ge 0) { [long]$zipAsset.size } else { 0L }
        $downloadCount = $null
        if ($null -ne $zipAsset.download_count -and [long]$zipAsset.download_count -ge 0) {
            $downloadCount = [long]$zipAsset.download_count
        }

        $publishedUtc = $null
        if ($null -ne $rel.published_at) {
            if ($rel.published_at -is [DateTimeOffset]) {
                $publishedUtc = $rel.published_at.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
            } elseif ($rel.published_at -is [DateTime]) {
                $dt = if ($rel.published_at.Kind -eq [DateTimeKind]::Unspecified) { [DateTime]::SpecifyKind($rel.published_at, [DateTimeKind]::Utc) } else { $rel.published_at.ToUniversalTime() }
                $publishedUtc = $dt.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
            } elseif ([string]$rel.published_at) {
                $parsedDate = [DateTimeOffset]::MinValue
                if ([DateTimeOffset]::TryParse([string]$rel.published_at, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsedDate)) {
                    $publishedUtc = $parsedDate.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
                }
            }
        }

        $notes = if ($null -ne $rel.body) { ([string]$rel.body).Replace("`r`n", "`n").Replace("`r", "`n") } else { '' }
        if ($notes.Length -gt $maxNotesLength) {
            $cut = $maxNotesLength
            if ([char]::IsHighSurrogate($notes[$cut - 1])) { $cut-- }
            $notes = $notes.Substring(0, $cut)
        }

        [void]$parsedReleases.Add([pscustomobject]@{
            Id            = $id
            Major         = $major
            Minor         = $minor
            Patch         = $patch
            Version       = $versionText
            Tag           = $expectedTag
            ReleaseId     = $releaseId
            AssetId       = $assetId
            ZipName       = $zipName
            ZipBytes      = $zipBytes
            Sha256        = $sha256
            HashAssetId   = $hashAssetId
            PublishedUtc  = $publishedUtc
            Notes         = $notes
            DownloadCount = $downloadCount
        })
    }

    if ($parsedReleases.Count -gt $maxReleases) {
        throw "Release count ($($parsedReleases.Count)) exceeds Waypoint v1 limit ($maxReleases)."
    }

    # Sort deterministically using locale-independent ordinal comparison: mod id ascending, then SemVer descending.
    $parsedReleases.Sort([System.Comparison[object]]{
        param($a, $b)
        $cmp = [StringComparer]::Ordinal.Compare($a.Id, $b.Id)
        if ($cmp -ne 0) { return $cmp }
        $cmp = $b.Major.CompareTo($a.Major)
        if ($cmp -ne 0) { return $cmp }
        $cmp = $b.Minor.CompareTo($a.Minor)
        if ($cmp -ne 0) { return $cmp }
        return $b.Patch.CompareTo($a.Patch)
    })
    $sortedReleases = $parsedReleases.ToArray()

    # Hash valid mods/<id>/icon.png files so Waypoint skips unchanged/absent icon HTTP requests.
    $iconEntries = New-Object System.Collections.Generic.List[string]
    $modsDir = Join-Path $Root 'mods'
    if (Test-Path -LiteralPath $modsDir -PathType Container) {
        $folders = New-Object System.Collections.Generic.List[System.IO.DirectoryInfo]
        foreach ($dir in (Get-ChildItem -LiteralPath $modsDir -Directory)) {
            [void]$folders.Add($dir)
        }
        $folders.Sort([System.Comparison[System.IO.DirectoryInfo]]{
            param($a, $b)
            return [StringComparer]::Ordinal.Compare($a.Name, $b.Name)
        })
        foreach ($folder in $folders) {
            $id = $folder.Name
            if (-not (IsValidSlot $id)) { continue }
            $iconPath = Join-Path $folder.FullName 'icon.png'
            if (-not (Test-Path -LiteralPath $iconPath -PathType Leaf)) { continue }
            $info = Get-Item -LiteralPath $iconPath
            if ($info.Length -lt 24 -or $info.Length -gt $maxIconBytes) { continue }
            $bytes = [IO.File]::ReadAllBytes($iconPath)
            if (-not (IsValidPngIcon $bytes)) { continue }
            [void]$iconEntries.Add("    $(Quote $id): $(Quote (Sha256Hex $bytes))")
        }
    }

    $releaseLines = New-Object System.Collections.Generic.List[string]
    foreach ($r in $sortedReleases) {
        $props = New-Object System.Collections.Generic.List[string]
        [void]$props.Add("`"id`": $(Quote $r.Id)")
        [void]$props.Add("`"version`": $(Quote $r.Version)")
        [void]$props.Add("`"tag`": $(Quote $r.Tag)")
        [void]$props.Add("`"releaseId`": $($r.ReleaseId)")
        [void]$props.Add("`"assetId`": $($r.AssetId)")
        [void]$props.Add("`"zipName`": $(Quote $r.ZipName)")
        [void]$props.Add("`"zipBytes`": $($r.ZipBytes)")
        if ($r.Sha256) {
            [void]$props.Add("`"sha256`": $(Quote $r.Sha256)")
        }
        if ($r.HashAssetId -gt 0) {
            [void]$props.Add("`"hashAssetId`": $($r.HashAssetId)")
        }
        if ($r.PublishedUtc) {
            [void]$props.Add("`"publishedUtc`": $(Quote $r.PublishedUtc)")
        }
        if ($r.Notes.Length -gt 0) {
            [void]$props.Add("`"notes`": $(Quote $r.Notes)")
        }
        if ($null -ne $r.DownloadCount) {
            [void]$props.Add("`"downloadCount`": $($r.DownloadCount)")
        }
        [void]$releaseLines.Add("    { " + ($props -join ', ') + " }")
    }

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append("{`n")
    [void]$sb.Append("  `"version`": 1,`n")
    [void]$sb.Append("  `"generatedUtc`": $(Quote $timestamp),`n")
    [void]$sb.Append("  `"repository`": $(Quote $repoName),`n")
    [void]$sb.Append("  `"repositoryId`": $repoId,`n")
    [void]$sb.Append("  `"ownerId`": $ownerId,`n")
    if ($iconEntries.Count -gt 0) {
        [void]$sb.Append("  `"icons`": {`n")
        [void]$sb.Append(($iconEntries -join ",`n"))
        [void]$sb.Append("`n  },`n")
    } else {
        [void]$sb.Append("  `"icons`": {},`n")
    }
    if ($releaseLines.Count -gt 0) {
        [void]$sb.Append("  `"releases`": [`n")
        [void]$sb.Append(($releaseLines -join ",`n"))
        [void]$sb.Append("`n  ]`n")
    } else {
        [void]$sb.Append("  `"releases`": []`n")
    }
    [void]$sb.Append("}`n")
    $json = $sb.ToString()
    # Match Waypoint ModRepository.MaxReleaseIndexBytes before comparing or replacing the index.
    if ([System.Text.Encoding]::UTF8.GetByteCount($json) -gt 10MB) {
        throw 'releases.json exceeds the Waypoint 10 MiB limit.'
    }

    $unchanged = $false
    if (Test-Path -LiteralPath $Output -PathType Leaf) {
        $existingBytes = [IO.File]::ReadAllBytes($Output)
        $hasBom = ($existingBytes.Length -ge 3 -and $existingBytes[0] -eq 0xEF -and $existingBytes[1] -eq 0xBB -and $existingBytes[2] -eq 0xBF)
        if (-not $hasBom) {
            $existing = [System.Text.Encoding]::UTF8.GetString($existingBytes)
            $strippedExisting = TryStripGeneratedUtc $existing
            $strippedJson = TryStripGeneratedUtc $json
            if ($null -ne $strippedExisting -and $null -ne $strippedJson) {
                $unchanged = [StringComparer]::Ordinal.Equals($strippedExisting, $strippedJson)
            }
        }
    }

    if ($Check) {
        if (-not $unchanged) {
            Write-Host "error: $Output is out of date: run .github/scripts/build-releases.ps1"
            exit 1
        }
        Write-Host "releases.json is current ($($sortedReleases.Count) releases, $($iconEntries.Count) icons)"
        exit 0
    }

    if ($unchanged) {
        Write-Host "releases.json is already up to date ($($sortedReleases.Count) releases, $($iconEntries.Count) icons)"
        exit 0
    }

    $parentDir = Split-Path -Path $Output -Parent
    if ($parentDir -and -not (Test-Path -LiteralPath $parentDir -PathType Container)) {
        [void](New-Item -ItemType Directory -Path $parentDir -Force)
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    $tempOutput = "$Output.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($tempOutput, $json, $utf8NoBom)
        if ($PSVersionTable.PSVersion.Major -ge 6) {
            [IO.File]::Move($tempOutput, $Output, $true)
        } elseif (Test-Path -LiteralPath $Output -PathType Leaf) {
            [IO.File]::Replace($tempOutput, $Output, [NullString]::Value)
        } else {
            [IO.File]::Move($tempOutput, $Output)
        }
    } finally {
        if (Test-Path -LiteralPath $tempOutput) {
            Remove-Item -LiteralPath $tempOutput -Force -ErrorAction SilentlyContinue
        }
    }
    Write-Host "wrote $Output ($($sortedReleases.Count) releases, $($iconEntries.Count) icons)"
} finally {
    if ($null -ne $httpClient) { $httpClient.Dispose() }
}
exit 0
