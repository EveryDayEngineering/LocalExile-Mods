<#
.SYNOPSIS
  Offline tests for .github/scripts/build-releases.ps1 using synthetic fixtures (zero network calls).
#>
$ErrorActionPreference = 'Stop'
$scriptDir = $PSScriptRoot
$builder = Join-Path $scriptDir 'build-releases.ps1'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ("le-mods-releases-test-" + [Guid]::NewGuid().ToString('N'))

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) { throw "FAIL: $message" }
    Write-Host "PASS: $message"
}

try {
    [void](New-Item -ItemType Directory -Path $tempRoot -Force)
    $modsDir = Join-Path $tempRoot 'mods'
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'a-z') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'aa') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'alpha') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'beta') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'badpng') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'badpng24') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'widepng') -Force)

    # Valid 1x1 PNG for a-z, aa, and alpha; short bogus bytes, >=24-byte bogus header, and >1024-wide PNG must be ignored; no icon for beta.
    $validPng = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==')
    $widePng = [byte[]]$validPng.Clone()
    $widePng[16] = 0; $widePng[17] = 0; $widePng[18] = 4; $widePng[19] = 1  # width = 1025 (> 1024)
    [IO.File]::WriteAllBytes((Join-Path $modsDir 'a-z/icon.png'), $validPng)
    [IO.File]::WriteAllBytes((Join-Path $modsDir 'aa/icon.png'), $validPng)
    [IO.File]::WriteAllBytes((Join-Path $modsDir 'alpha/icon.png'), $validPng)
    [IO.File]::WriteAllText((Join-Path $modsDir 'badpng/icon.png'), 'not a png')
    [IO.File]::WriteAllText((Join-Path $modsDir 'badpng24/icon.png'), ('x' * 32))
    [IO.File]::WriteAllBytes((Join-Path $modsDir 'widepng/icon.png'), $widePng)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $expectedIconHash = ([BitConverter]::ToString($sha.ComputeHash($validPng)).Replace('-', '').ToLowerInvariant()) }
    finally { $sha.Dispose() }

    $repoJsonPath = Join-Path $tempRoot 'repo.json'
    [IO.File]::WriteAllText($repoJsonPath, @'
{
  "id": 1449354012,
  "private": false,
  "full_name": "LocalExile/LocalExile-Mods",
  "owner": {
    "id": 349515513,
    "login": "LocalExile"
  }
}
'@)

    $digestA = 'a' * 64
    $digestB = 'b' * 64
    # Place an emoji (UTF-16 surrogate pair) right across the 4096-char boundary to verify safe truncation.
    $longNotes = ('x' * 4095) + [char]::ConvertFromUtf32(0x1F525) + 'tail'
    $arabicOne = [char]0x0661
    $releasesJsonPath = Join-Path $tempRoot 'releases-input.json'
    $releasesFixture = @"
[
  {
    "id": 1001,
    "tag_name": "beta-v1.0.0",
    "draft": false,
    "prerelease": false,
    "published_at": "2026-12-01T08:30:00+02:00",
    "body": "Initial \"beta\" C:\\path\u0001\r\nLine 2",
    "assets": [
      {
        "id": 2001,
        "name": "beta-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/beta-v1.0.0/beta-1.0.0.zip",
        "size": 1024,
        "download_count": 42,
        "digest": "sha256:$digestB"
      }
    ]
  },
  {
    "id": 1002,
    "tag_name": "alpha-v1.2.0",
    "draft": false,
    "prerelease": false,
    "published_at": "2026-12-10T10:00:00Z",
    "body": "$longNotes",
    "assets": [
      {
        "id": 2002,
        "name": "alpha-1.2.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v1.2.0/alpha-1.2.0.zip",
        "size": 4096,
        "download_count": 100,
        "digest": "sha256:$($digestA.ToUpperInvariant())"
      }
    ]
  },
  {
    "id": 1003,
    "tag_name": "alpha-v1.1.0",
    "draft": false,
    "prerelease": false,
    "published_at": "2026-12-05T10:00:00Z",
    "body": "Sidecar only",
    "assets": [
      {
        "id": 2003,
        "name": "alpha-1.1.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v1.1.0/alpha-1.1.0.zip",
        "size": 3000,
        "download_count": 15
      },
      {
        "id": 2004,
        "name": "alpha-1.1.0.zip.sha256",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v1.1.0/alpha-1.1.0.zip.sha256",
        "size": 65
      }
    ]
  },
  {
    "id": 1004,
    "tag_name": "alpha-v2.0.0",
    "draft": true,
    "prerelease": false,
    "assets": [
      {
        "id": 2005,
        "name": "alpha-2.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v2.0.0/alpha-2.0.0.zip",
        "size": 5000,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1005,
    "tag_name": "alpha-v1.3.0",
    "draft": false,
    "prerelease": true,
    "assets": [
      {
        "id": 2006,
        "name": "alpha-1.3.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v1.3.0/alpha-1.3.0.zip",
        "size": 5000,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1006,
    "tag_name": "nohash-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2007,
        "name": "nohash-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/nohash-v1.0.0/nohash-1.0.0.zip",
        "size": 1000
      }
    ]
  },
  {
    "id": 1007,
    "tag_name": "Upper-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2008,
        "name": "Upper-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/Upper-v1.0.0/Upper-1.0.0.zip",
        "size": 1000,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1008,
    "tag_name": "nul-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2009,
        "name": "nul-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/nul-v1.0.0/nul-1.0.0.zip",
        "size": 1000,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1009,
    "tag_name": "aa-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2010,
        "name": "aa-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/aa-v1.0.0/aa-1.0.0.zip",
        "size": 512,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1010,
    "tag_name": "a-z-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2011,
        "name": "a-z-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/a-z-v1.0.0/a-z-1.0.0.zip",
        "size": 512,
        "digest": "sha256:$digestA"
      }
    ]
  },
  {
    "id": 1011,
    "tag_name": "sidecarnourl-v1.0.0",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2012,
        "name": "sidecarnourl-1.0.0.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/sidecarnourl-v1.0.0/sidecarnourl-1.0.0.zip",
        "size": 512
      },
      {
        "id": 2013,
        "name": "sidecarnourl-1.0.0.zip.sha256",
        "browser_download_url": "",
        "size": 65
      }
    ]
  },
  {
    "id": 1012,
    "tag_name": "alpha-v${arabicOne}.2.3",
    "draft": false,
    "prerelease": false,
    "assets": [
      {
        "id": 2014,
        "name": "alpha-1.2.3.zip",
        "browser_download_url": "https://github.com/LocalExile/LocalExile-Mods/releases/download/alpha-v1.2.3/alpha-1.2.3.zip",
        "size": 512,
        "digest": "sha256:$digestA"
      }
    ]
  }
]
"@
    [IO.File]::WriteAllText($releasesJsonPath, $releasesFixture)

    $outputPath = Join-Path $tempRoot 'releases.json'
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-15T20:00:00Z'
    Assert-True (Test-Path -LiteralPath $outputPath) 'generates releases.json offline'

    $rawBytes = [IO.File]::ReadAllBytes($outputPath)
    Assert-True (-not ($rawBytes.Length -ge 3 -and $rawBytes[0] -eq 0xEF -and $rawBytes[1] -eq 0xBB -and $rawBytes[2] -eq 0xBF)) 'writes UTF-8 without BOM'
    $rawText = [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8)
    Assert-True (-not $rawText.Contains("`r")) 'writes LF-only line endings'

    $doc = $rawText | ConvertFrom-Json
    Assert-True ($doc.version -eq 1) 'sets version = 1'
    Assert-True ($doc.repository -ceq 'LocalExile/LocalExile-Mods') 'preserves canonical repository name'
    Assert-True ($doc.repositoryId -eq 1449354012 -and $doc.ownerId -eq 349515513) 'records numeric GitHub repository and owner IDs'
    Assert-True ($doc.icons.alpha -ceq $expectedIconHash) 'hashes valid PNG icons'
    $iconKeys = @($doc.icons.PSObject.Properties | ForEach-Object { $_.Name })
    Assert-True ($iconKeys.Count -eq 3 -and $iconKeys -cnotcontains 'badpng' -and $iconKeys -cnotcontains 'badpng24' -and $iconKeys -cnotcontains 'widepng' -and $iconKeys -cnotcontains 'beta') 'ignores short, bad-header, >1024px, and absent icons'
    Assert-True ($iconKeys[0] -ceq 'a-z' -and $iconKeys[1] -ceq 'aa' -and $iconKeys[2] -ceq 'alpha') 'sorts icon keys in locale-independent ordinal order (a-z before aa)'

    $rels = @($doc.releases)
    Assert-True ($rels.Count -eq 5) 'filters drafts, prereleases, unhashed, sidecars without download URL, uppercase, Unicode-digit, and reserved-name releases'
    Assert-True ($rels[0].id -ceq 'a-z' -and $rels[1].id -ceq 'aa') 'sorts release mod ids in locale-independent ordinal order (a-z before aa)'
    Assert-True ($rels[2].id -ceq 'alpha' -and $rels[2].version -ceq '1.2.0') 'sorts by mod id asc then SemVer desc (alpha 1.2.0)'
    Assert-True ($rels[3].id -ceq 'alpha' -and $rels[3].version -ceq '1.1.0') 'sorts by mod id asc then SemVer desc (alpha 1.1.0)'
    Assert-True ($rels[4].id -ceq 'beta' -and $rels[4].version -ceq '1.0.0') 'sorts by mod id asc then SemVer desc (beta 1.0.0)'
    Assert-True ($rels[2].sha256 -ceq $digestA) 'lowercases sha256 digest'
    Assert-True ($rels[2].notes.Length -eq 4095 -and -not [char]::IsHighSurrogate($rels[2].notes[$rels[2].notes.Length - 1])) 'clamps notes without splitting UTF-16 surrogate pairs'
    Assert-True ($null -eq $rels[3].sha256 -and $rels[3].hashAssetId -eq 2004) 'records hashAssetId when only .sha256 sidecar exists'
    Assert-True ($rels[4].notes -ceq "Initial `"beta`" C:\path$([char]1)`nLine 2") 'normalizes CRLF and escapes quotes, backslashes, and control characters in notes'
    Assert-True ($rawText.Contains('"publishedUtc": "2026-12-01T06:30:00Z"')) 'converts offset-bearing published_at timestamps to UTC accurately'

    # Re-running with a newer timestamp must NOT modify the file when content is unchanged.
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-16T04:00:00Z'
    $afterRerun = [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8)
    Assert-True ($afterRerun -ceq $rawText) 'preserves timestamp and file bytes when only generatedUtc would change'

    # -Check succeeds when current even with a different timestamp.
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-17T04:00:00Z' -Check
    Assert-True ($LASTEXITCODE -eq 0) '-Check passes when releases.json is current'

    # -Check fails when missing, when generatedUtc is corrupt, or when CRLF/BOM drift is introduced.
    $missingOutput = Join-Path $tempRoot 'missing-releases.json'
    & $builder -Root $tempRoot -Output $missingOutput -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when releases.json is missing'

    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [IO.File]::WriteAllText($outputPath, $rawText.Replace('"2026-12-15T20:00:00Z"', '"invalid"'), $utf8NoBom)
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when existing generatedUtc is invalid'

    [IO.File]::WriteAllText($outputPath, $rawText.Replace('"2026-12-15T20:00:00Z"', '"2026-02-30T20:00:00Z"'), $utf8NoBom)
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when existing generatedUtc is an impossible calendar date'

    [IO.File]::WriteAllText($outputPath, $rawText.Replace('"2026-12-15T20:00:00Z"', '"<TIMESTAMP>"'), $utf8NoBom)
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when existing generatedUtc matches sentinel text'

    # Normal regeneration repairs an impossible calendar date back to a valid UTC timestamp.
    [IO.File]::WriteAllText($outputPath, $rawText.Replace('"2026-12-15T20:00:00Z"', '"2026-02-30T20:00:00Z"'), $utf8NoBom)
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-15T20:00:00Z'
    Assert-True ([IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8) -ceq $rawText) 'repairs impossible calendar date in existing generatedUtc on normal run'

    [IO.File]::WriteAllText($outputPath, $rawText.Replace("`n", "`r`n"), $utf8NoBom)
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when existing file uses CRLF endings'

    [IO.File]::WriteAllText($outputPath, $rawText, (New-Object System.Text.UTF8Encoding $true))
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -Check
    Assert-True ($LASTEXITCODE -ne 0) '-Check fails when existing file has a UTF-8 BOM'

    # Re-running repairs corrupt format/BOM back to deterministic UTF-8 without BOM + LF.
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-15T20:00:00Z'
    $repairedBytes = [IO.File]::ReadAllBytes($outputPath)
    Assert-True (-not ($repairedBytes.Length -ge 3 -and $repairedBytes[0] -eq 0xEF -and $repairedBytes[1] -eq 0xBB -and $repairedBytes[2] -eq 0xBF) -and [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8) -ceq $rawText) 'repairs BOM/CRLF/timestamp drift on normal run'

    # Non-positive MaxPages, invalid GeneratedUtc, and missing private boolean fail closed without touching existing output.
    $badPages = $false
    try { & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -MaxPages 0 }
    catch { $badPages = $true }
    Assert-True ($badPages -and [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8) -ceq $rawText) 'rejects non-positive -MaxPages without touching existing snapshot'

    $badGen = $false
    try { & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc 'not-a-timestamp' }
    catch { $badGen = $true }
    Assert-True ($badGen -and [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8) -ceq $rawText) 'rejects invalid -GeneratedUtc without touching existing snapshot'

    $missingPrivatePath = Join-Path $tempRoot 'repo-missing-private.json'
    [IO.File]::WriteAllText($missingPrivatePath, '{"id":1449354012,"full_name":"LocalExile/LocalExile-Mods","owner":{"id":349515513,"login":"LocalExile"}}')
    $badPrivate = $false
    try { & $builder -Root $tempRoot -Output $outputPath -RepoJson $missingPrivatePath -ReleasesJson $releasesJsonPath }
    catch { $badPrivate = $true }
    Assert-True ($badPrivate -and [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8) -ceq $rawText) 'rejects repository metadata missing explicit private=false'

    # The final API page can contain just one release (101, 201, ...).
    $first = ($releasesFixture | ConvertFrom-Json)[0]
    [IO.File]::WriteAllText($releasesJsonPath, (ConvertTo-Json -InputObject @($first) -Depth 6))
    & $builder -Root $tempRoot -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath
    $single = [IO.File]::ReadAllText($outputPath)
    $rows = ($single | ConvertFrom-Json).releases
    Assert-True ($rows.Count -eq 1 -and $rows[0].releaseId -eq 1001) 'keeps a one-release page'

    # Three UTF-8 bytes per character: below 10 MiB in characters but above it on the wire.
    $notes = ([string][char]0x754c) * 4096
    $large = foreach ($i in 1..860) {
        @{
            id = $i
            tag_name = "beta-v1.0.$i"
            body = $notes
            assets = @(@{ id = 2000 + $i; name = "beta-1.0.$i.zip"; digest = "sha256:$digestB"
                          browser_download_url = "https://example.com/beta-1.0.$i.zip" })
        }
    }
    [IO.File]::WriteAllText($releasesJsonPath, (ConvertTo-Json -InputObject $large -Depth 6 -Compress))
    $rejected = $false
    try {
        & $builder -Root $tempRoot -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath
    } catch {
        if ($_.Exception.Message -notlike '*10 MiB*') { throw }
        $rejected = $true
    }
    Assert-True ($rejected -and [IO.File]::ReadAllText($outputPath) -ceq $single) 'oversized UTF-8 index leaves previous snapshot intact'

    Write-Host 'All build-releases.ps1 offline tests passed.'
} finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit 0
