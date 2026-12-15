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
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'alpha') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'beta') -Force)
    [void](New-Item -ItemType Directory -Path (Join-Path $modsDir 'badpng') -Force)

    # Valid 1x1 PNG for alpha; bogus bytes for badpng (must be ignored); no icon for beta.
    $validPng = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==')
    [IO.File]::WriteAllBytes((Join-Path $modsDir 'alpha/icon.png'), $validPng)
    [IO.File]::WriteAllText((Join-Path $modsDir 'badpng/icon.png'), 'not a png')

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
    $longNotes = 'x' * 5000
    $releasesJsonPath = Join-Path $tempRoot 'releases-input.json'
    $releasesFixture = @"
[
  {
    "id": 1001,
    "tag_name": "beta-v1.0.0",
    "draft": false,
    "prerelease": false,
    "published_at": "2026-12-01T08:30:00Z",
    "body": "Initial beta release\r\nLine 2",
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
    Assert-True ($null -eq $doc.icons.badpng -and $null -eq $doc.icons.beta) 'ignores invalid or absent icons'

    $rels = @($doc.releases)
    Assert-True ($rels.Count -eq 3) 'filters drafts, prereleases, unhashed, uppercase, and reserved-name releases'
    Assert-True ($rels[0].id -ceq 'alpha' -and $rels[0].version -ceq '1.2.0') 'sorts by mod id asc then SemVer desc (entry 0)'
    Assert-True ($rels[1].id -ceq 'alpha' -and $rels[1].version -ceq '1.1.0') 'sorts by mod id asc then SemVer desc (entry 1)'
    Assert-True ($rels[2].id -ceq 'beta' -and $rels[2].version -ceq '1.0.0') 'sorts by mod id asc then SemVer desc (entry 2)'
    Assert-True ($rels[0].sha256 -ceq $digestA) 'lowercases sha256 digest'
    Assert-True ($rels[0].notes.Length -eq 4096) 'clamps notes to 4096 characters'
    Assert-True ($null -eq $rels[1].sha256 -and $rels[1].hashAssetId -eq 2004) 'records hashAssetId when only .sha256 sidecar exists'
    Assert-True ($rels[2].notes -ceq "Initial beta release`nLine 2") 'normalizes CRLF in notes'

    # Re-running with a newer timestamp must NOT modify the file when content is unchanged.
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-16T04:00:00Z'
    $afterRerun = [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8)
    Assert-True ($afterRerun -ceq $rawText) 'preserves timestamp and file bytes when only generatedUtc would change'

    # -Check succeeds when current even with a different timestamp.
    & $builder -Root $tempRoot -Output $outputPath -RepoJson $repoJsonPath -ReleasesJson $releasesJsonPath -GeneratedUtc '2026-12-17T04:00:00Z' -Check
    Assert-True ($LASTEXITCODE -eq 0) '-Check passes when releases.json is current'

    Write-Host 'All build-releases.ps1 offline tests passed.'
} finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
