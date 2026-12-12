<#
.SYNOPSIS
  Validates every mod under mods/ and writes mods.json and the Mods table in README.md.
.DESCRIPTION
  Run automatically by GitHub Actions after a pull request merges to main (and usable locally from the repository root).
  -Validate checks every mod folder against AGENTS.md without requiring mods.json or README.md to be updated first
  (the pull request check runs it).
  -Check validates every mod and fails if mods.json or README.md is out of date.
  -RequireServerFolder <ids> requires the named mods (e.g. mods touched in a PR) to place server code in Server/.
  Runs on Windows PowerShell 5.1 and PowerShell 7; the JSON is written by hand so both write the same bytes.
#>
param(
    [switch]$Check,
    [switch]$Validate,
    [string[]]$RequireServerFolder = @()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$index = Join-Path $root 'mods.json'
$readmePath = Join-Path $root 'README.md'
$problems = New-Object System.Collections.Generic.List[string]
$maxModBytes = 50 * 1024 * 1024
$maxIconBytes = 1024 * 1024
$maxIconSide = 1024
$forbiddenExtensions = @('.dll', '.pdb', '.exe', '.zip', '.nupkg', '.so', '.dylib', '.msi', '.bat', '.cmd', '.ps1', '.sh')
$requireServerSet = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
foreach ($req in $RequireServerFolder) {
    if ($req) { [void]$requireServerSet.Add($req) }
}

function Quote([string]$text) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    foreach ($c in $text.ToCharArray()) {
        switch ($c) {
            '"' { [void]$sb.Append('\"') }
            '\' { [void]$sb.Append('\\') }
            "`n" { [void]$sb.Append('\n') }
            "`r" { [void]$sb.Append('\r') }
            "`t" { [void]$sb.Append('\t') }
            default { if ([int]$c -lt 32) { [void]$sb.Append(('\u{0:x4}' -f [int]$c)) } else { [void]$sb.Append($c) } }
        }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Text($manifest, [string]$name, [string]$fallback) {
    $property = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
    if ($null -eq $property -or $null -eq $property.Value) { return $fallback }
    return [string]$property.Value
}

function IsIgnoredBuildPath([string]$relativePath) {
    $parts = $relativePath -split '[/\\]'
    foreach ($part in $parts) {
        if ($part -cin 'bin', 'obj') { return $true }
    }
    return $false
}

function CheckPngIcon([string]$iconPath, [string]$where) {
    $info = Get-Item -LiteralPath $iconPath
    if ($info.Length -gt $maxIconBytes) {
        $problems.Add("${where}/icon.png: exceeds 1 MB ($($info.Length) bytes)")
        return
    }
    $bytes = [IO.File]::ReadAllBytes($iconPath)
    if ($bytes.Length -lt 24 -or $bytes[0] -ne 0x89 -or $bytes[1] -ne 0x50 -or $bytes[2] -ne 0x4E -or $bytes[3] -ne 0x47 -or $bytes[4] -ne 0x0D -or $bytes[5] -ne 0x0A -or $bytes[6] -ne 0x1A -or $bytes[7] -ne 0x0A) {
        $problems.Add("${where}/icon.png: not a valid PNG file")
        return
    }
    $width = ([int]$bytes[16] -shl 24) -bor ([int]$bytes[17] -shl 16) -bor ([int]$bytes[18] -shl 8) -bor [int]$bytes[19]
    $height = ([int]$bytes[20] -shl 24) -bor ([int]$bytes[21] -shl 16) -bor ([int]$bytes[22] -shl 8) -bor [int]$bytes[23]
    if ($width -le 0 -or $height -le 0 -or $width -gt $maxIconSide -or $height -gt $maxIconSide) {
        $problems.Add("${where}/icon.png: dimensions ${width}x${height} exceed ${maxIconSide}x${maxIconSide}")
    }
}

$entries = @()
$tableRows = @()
$folders = Get-ChildItem -LiteralPath (Join-Path $root 'mods') -Directory | Sort-Object Name
foreach ($folder in $folders) {
    $id = $folder.Name
    $where = "mods/$id"
    if ($id -cnotmatch '^[a-z0-9][a-z0-9_.-]{0,127}$') { $problems.Add("${where}: the folder name is the mod's id, in lower case"); continue }
    $manifestPath = Join-Path $folder.FullName 'mod.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { $problems.Add("${where}: mod.json is missing"); continue }
    if (-not (Test-Path -LiteralPath (Join-Path $folder.FullName 'README.md'))) { $problems.Add("${where}: README.md is missing") }
    try { $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $problems.Add("${where}/mod.json: $($_.Exception.Message)"); continue }
    if ((Text $manifest 'id' $id) -cne $id) { $problems.Add("${where}/mod.json: id is not the folder's name") }
    $version = Text $manifest 'version' ''
    if ($version -notmatch '^\d+\.\d+\.\d+$') { $problems.Add("${where}/mod.json: version is not <major>.<minor>.<patch>") }

    $author = (Text $manifest 'author' '').Trim()
    $legacyBuiltIns = @('fastcampaign', 'gm-commands', 'itemquantity', 'itemrarity')
    if (-not $author) { $problems.Add("${where}/mod.json: author is missing") }
    elseif ($author -imatch '^(Claude|ChatGPT|GPT-?4|GPT-?5|Gemini|Copilot|OpenAI|Anthropic)$') {
        $problems.Add("${where}/mod.json: author must be the human author's name, not '$author'")
    }
    elseif ($author -ieq 'LocalExile' -and ($legacyBuiltIns -cnotcontains $id)) {
        $problems.Add("${where}/mod.json: author must be the human author's name, not 'LocalExile'")
    }

    # Check folder size (max 50 MB) and forbidden binary/script files.
    $allFiles = @(Get-ChildItem -LiteralPath $folder.FullName -Recurse -File | Where-Object {
        $rel = $_.FullName.Substring($folder.FullName.Length + 1)
        -not (IsIgnoredBuildPath $rel)
    })
    $totalBytes = [long]0
    foreach ($f in $allFiles) { $totalBytes += $f.Length }
    if ($totalBytes -gt $maxModBytes) {
        $mb = [Math]::Round($totalBytes / 1048576.0, 2)
        $problems.Add("${where}: folder size is ${mb} MB, exceeding the 50 MB limit")
    }
    $forbidden = @($allFiles | Where-Object { $forbiddenExtensions -contains $_.Extension.ToLowerInvariant() })
    if ($forbidden.Count) {
        $problems.Add("${where}: forbidden binary/script files committed ($($forbidden.Name -join ', ')); built files reach players through releases and shell/executable scripts are not allowed")
    }

    $iconPath = Join-Path $folder.FullName 'icon.png'
    if (Test-Path -LiteralPath $iconPath -PathType Leaf) { CheckPngIcon $iconPath $where }

    $serverDir = Join-Path $folder.FullName 'Server'
    $clientDir = Join-Path $folder.FullName 'Client'
    $hasServerDir = Test-Path -LiteralPath $serverDir -PathType Container
    $hasClientDir = Test-Path -LiteralPath $clientDir -PathType Container

    $rootProjects = @(Get-ChildItem -LiteralPath $folder.FullName -Filter '*.csproj' -File)
    $serverProjects = @(if ($hasServerDir) { Get-ChildItem -LiteralPath $serverDir -Filter '*.csproj' -File })
    $projects = @($serverProjects) + @($rootProjects)
    $rootScripts = @(Get-ChildItem -LiteralPath $folder.FullName -Filter '*.cs' -File)
    $serverScripts = @(if ($hasServerDir) { Get-ChildItem -LiteralPath $serverDir -Filter '*.cs' -File })
    $scripts = @($serverScripts) + @($rootScripts)

    if ($projects.Count -gt 1) { $problems.Add("${where}: more than one server project") }
    if ($projects.Count -eq 1 -and $projects[0].BaseName.ToLowerInvariant() -cne $id) { $problems.Add("${where}: the project's name in lower case is not the id") }
    if (-not $projects.Count -and -not $scripts.Count) { $problems.Add("${where}: no scripts and no project") }

    # Script mods ship everything in their folder; Python scripts must never be shipped inside a script mod.
    if (-not $projects.Count) {
        $pyFiles = @($allFiles | Where-Object { $_.Extension.ToLowerInvariant() -eq '.py' })
        if ($pyFiles.Count) { $problems.Add("${where}: Python files ($($pyFiles.Name -join ', ')) are not allowed inside a script mod") }
    }

    # New/updated mods in PRs must keep server code inside Server/.
    if ($requireServerSet.Contains($id)) {
        if ($rootProjects.Count -gt 0) {
            $problems.Add("${where}: move the server project ($($rootProjects[0].Name)) and server code into ${where}/Server/ (keep shared files at root)")
        }
        if (-not $hasServerDir -or ($serverProjects.Count -eq 0 -and $serverScripts.Count -eq 0)) {
            $problems.Add("${where}: server code must live in ${where}/Server/ (Client/ for LECE client code, root for shared files and metadata)")
        }
    }

    # Strict Client/ <-> Server/ isolation checks.
    if ($hasClientDir) {
        $clientProjects = @(Get-ChildItem -LiteralPath $clientDir -Filter '*.csproj' -File)
        if ($clientProjects.Count -gt 1) { $problems.Add("${where}/Client: more than one client project") }
        if ($clientProjects.Count -eq 1 -and -not (Test-Path -LiteralPath (Join-Path $clientDir 'Directory.Build.props') -PathType Leaf)) {
            $problems.Add("${where}/Client: Directory.Build.props is required so the client project does not inherit server references")
        }
        $clientFiles = @(Get-ChildItem -LiteralPath $clientDir -Recurse -File | Where-Object { $_.Extension -in '.csproj', '.cs', '.props' })
        foreach ($cf in $clientFiles) {
            $content = Get-Content -LiteralPath $cf.FullName -Raw -Encoding UTF8
            if ($content -match '(?i)(\.\.[/\\]Server[/\\]|[/\\]Server[/\\])') {
                $problems.Add("${where}/Client/$($cf.Name): Client/ cannot reference Server/ (put shared files at ${where}/ root)")
            }
            if ($cf.Extension -eq '.csproj' -and $content -match '(?i)(GameServer\.(Modding|Gateway|Core)|Modules[/\\]Core[/\\]Game)') {
                $problems.Add("${where}/Client/$($cf.Name): client project cannot reference LocalExile server projects")
            }
        }
    }
    $serverCheckFiles = @()
    if ($hasServerDir) {
        $serverCheckFiles += @(Get-ChildItem -LiteralPath $serverDir -Recurse -File | Where-Object { $_.Extension -in '.csproj', '.cs', '.props' })
    }
    if ($rootProjects.Count -gt 0) { $serverCheckFiles += $rootProjects }
    foreach ($sf in $serverCheckFiles) {
        $content = Get-Content -LiteralPath $sf.FullName -Raw -Encoding UTF8
        if ($content -match '(?i)(\.\.[/\\]Client[/\\]|Include\s*=\s*"[^"]*Client[/\\])') {
            $problems.Add("${where}: server file $($sf.Name) cannot reference Client/ (put shared files at ${where}/ root)")
        }
        if ($sf.Extension -eq '.csproj' -and $content -match '(?i)LocalExile\.Client\.Sdk') {
            $problems.Add("${where}: server project $($sf.Name) cannot reference LocalExile.Client.Sdk")
        }
    }

    $clients = @()
    $clientsProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'compatibleClientVersions' } | Select-Object -First 1
    if ($clientsProperty -and $clientsProperty.Value) { $clients = @($clientsProperty.Value | ForEach-Object { [string]$_ }) }
    if (-not $clients.Count) { $problems.Add("${where}/mod.json: compatibleClientVersions names no LocalExile version") }
    foreach ($client in $clients) {
        if ($client -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { $problems.Add("${where}/mod.json: compatibleClientVersions holds '$client', not a LocalExile version such as 0.2.0-beta") }
    }

    # As the Gateway reads them: the value a string, the two folders in that case (a Linux server finds no other).
    $leaguesProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'leagues' } | Select-Object -First 1
    $leagues = 'all'
    if ($leaguesProperty -and $leaguesProperty.Value -is [string]) { $leagues = $leaguesProperty.Value }
    if ($leaguesProperty -and $leagues -cne $leaguesProperty.Value -or $leagues -cnotin 'all', 'listed') { $problems.Add("${where}/mod.json: leagues is not ""all"" or ""listed"""); $leagues = 'all' }
    Get-ChildItem -LiteralPath $folder.FullName -Directory | Where-Object { $_.Name -in 'Leagues', 'sql' -and $_.Name -cnotin 'Leagues', 'sql' } |
        ForEach-Object { $problems.Add("${where}: the folder $($_.Name) is named Leagues or sql, in that case") }

    $depends = @()
    $dependsProperty = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'depends' } | Select-Object -First 1
    if ($dependsProperty -and $dependsProperty.Value) { $depends = @($dependsProperty.Value | ForEach-Object { [string]$_ }) }

    $description = (Text $manifest 'description' '').Trim()
    $fields = [ordered]@{
        id                       = Quote $id
        name                     = Quote (Text $manifest 'name' $id)
        description              = Quote $description
        author                   = Quote $author
        version                  = Quote $version
        compatibleClientVersions = '[' + (($clients | ForEach-Object { Quote $_ }) -join ', ') + ']'
        kind                     = Quote ((Text $manifest 'kind' 'feature').ToLowerInvariant())
        type                     = Quote ($(if ($projects.Count) { 'project' } else { 'script' }))
        path                     = Quote $where
        depends                  = '[' + (($depends | ForEach-Object { Quote $_ }) -join ', ') + ']'
        leagues                  = Quote $leagues
        settings                 = $(if (Test-Path -LiteralPath (Join-Path $folder.FullName 'settings.json')) { 'true' } else { 'false' })
    }
    $entries += '    { ' + (($fields.Keys | ForEach-Object { "$(Quote $_): $($fields[$_])" }) -join ', ') + ' }'

    $summary = ($description -replace '\r?\n', ' ') -replace '\|', '\|'
    if ($leagues -ceq 'listed' -and $summary -notmatch '(?i)league''?s mod') {
        $trimmed = $summary.TrimEnd('.')
        $summary = if ($trimmed) { "$trimmed (a league's mod)" } else { "a league's mod" }
    }
    $tableRows += "| [$id](mods/$id/) | $summary |"
}

if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "error: $_" }
    exit 1
}

if ($Validate) {
    Write-Host "validated $($folders.Count) mods"
    exit 0
}

$json = "{`n  `"version`": 1,`n  `"mods`": [`n" + ($entries -join ",`n") + "`n  ]`n}`n"

$readmeStart = '<!-- mods-table:start -->'
$readmeEnd = '<!-- mods-table:end -->'
$readmeCurrent = if (Test-Path -LiteralPath $readmePath) { [IO.File]::ReadAllText($readmePath).Replace("`r`n", "`n") } else { '' }
$startIdx = $readmeCurrent.IndexOf($readmeStart, [StringComparison]::Ordinal)
$endIdx = $readmeCurrent.IndexOf($readmeEnd, [StringComparison]::Ordinal)
if ($startIdx -lt 0 -or $endIdx -lt 0 -or $endIdx -lt $startIdx) {
    Write-Host "error: README.md is missing $readmeStart / $readmeEnd markers"
    exit 1
}
$tableBlock = "$readmeStart`n| Mod | What it does |`n|---|---|`n" + ($tableRows -join "`n") + "`n$readmeEnd"
$readmeUpdated = $readmeCurrent.Substring(0, $startIdx) + $tableBlock + $readmeCurrent.Substring($endIdx + $readmeEnd.Length)

if ($Check) {
    $current = if (Test-Path -LiteralPath $index) { [IO.File]::ReadAllText($index).Replace("`r`n", "`n") } else { '' }
    $stale = $false
    if ($current -cne $json) {
        Write-Host 'error: mods.json is out of date: run .github/scripts/build-index.ps1'
        $stale = $true
    }
    if ($readmeCurrent -cne $readmeUpdated) {
        Write-Host 'error: README.md mods table is out of date: run .github/scripts/build-index.ps1'
        $stale = $true
    }
    if ($stale) { exit 1 }
    Write-Host "mods.json and README.md are current ($($folders.Count) mods)"
    exit 0
}

$utf8NoBom = New-Object System.Text.UTF8Encoding $false
[IO.File]::WriteAllText($index, $json, $utf8NoBom)
[IO.File]::WriteAllText($readmePath, $readmeUpdated, $utf8NoBom)
Write-Host "wrote mods.json and README.md ($($folders.Count) mods)"
