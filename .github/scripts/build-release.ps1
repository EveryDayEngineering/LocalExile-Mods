<#
.SYNOPSIS
  Builds one mod's release zip, <id>-<version>.zip, and its release notes, into out/.
.DESCRIPTION
  The zip holds exactly what goes into a LocalExile's Mods/Binaries/<id>/ (AGENTS.md, "Releases"):
  - a project mod: its build output, <id>.dll with mod.json, settings.json and the other files it copies, without the
    server's own assemblies (the Gateway has them) or .pdb files, and with the Leagues/ and sql/ folders it brings;
  - a script mod: its root files (shared *.cs, mod.json, settings.json, icon.png, data/assets) and its Server/*.cs
    scripts, without README.md, Client/, bin/, obj/, or tests/.
  A project mod builds against GameServer.Modding, the Gateway, Core and Game of the LocalExile checkout in -LocalExileRoot (by default LocalExile/
  beside this repository); the notes name that checkout's commit. The mod's build goes to out/, never into that checkout's
  Mods/Binaries/. The LocalExile modules it references (Game, and Harvest or Social for some) are built in Release into
  their own bin/ there, which a running Gateway reloads: stop it first, or use another checkout.
  A mod with a nativeClient block in its mod.json also ships its client half for LECE: its Client/*.csproj, built against
  the LocalExile.Client.Sdk package in -ClientSdkFeed (a folder holding the .nupkg files of LocalExile-ClientExtender releases),
  and its payload folder.
  -Tag (<id>-v<version>, as the release workflow passes it) fails when the mod's mod.json has another version.
  Run from the repository root: .github/scripts/build-release.ps1 itemquantity
#>
param(
    [Parameter(Position = 0)][string]$Id,
    [string]$Tag,
    [string]$LocalExileRoot,
    [string]$ClientSdkFeed,
    [string]$OutFolder
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $LocalExileRoot) { $LocalExileRoot = Join-Path (Split-Path $root -Parent) 'LocalExile' }
if (-not $OutFolder) { $OutFolder = Join-Path $root 'out' }
$LocalExileRoot = (Resolve-Path -LiteralPath $LocalExileRoot).Path
New-Item -ItemType Directory -Force -Path $OutFolder | Out-Null
$OutFolder = (Resolve-Path -LiteralPath $OutFolder).Path

$tagVersion = $null
if ($Tag) {
    if ($Tag -notmatch '\A([a-z0-9][a-z0-9_.-]*)-v(\d+\.\d+\.\d+)\z') { throw "The tag $Tag is not <id>-v<major>.<minor>.<patch>." }
    if ($Id -and $Id -ne $Matches[1]) { throw "The tag $Tag is not for the mod $Id." }
    $Id = $Matches[1]
    $tagVersion = $Matches[2]
}
if (-not $Id) { throw 'Name the mod: .github/scripts/build-release.ps1 <id>, or -Tag <id>-v<version>.' }

$folder = Join-Path (Join-Path $root 'mods') $Id
if (-not (Test-Path -LiteralPath (Join-Path $folder 'mod.json'))) { throw "There is no mod $Id (mods/$Id/mod.json)." }
$manifest = Get-Content -LiteralPath (Join-Path $folder 'mod.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = [string]$manifest.version
if ($manifest.id -ne $Id) { throw "mods/$Id/mod.json says its id is $($manifest.id)." }
if ($version -notmatch '\A\d+\.\d+\.\d+\z') { throw "mods/$Id/mod.json has the version '$version', not <major>.<minor>.<patch>." }
if ($tagVersion -and $tagVersion -ne $version) { throw "The tag $Tag does not match mods/$Id/mod.json, which is version ${version}: bump it, or tag $Id-v$version." }

$name = "$Id-$version"
$stage = Join-Path $OutFolder $name
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null

$serverDir = Join-Path $folder 'Server'
$rootProjects = @(Get-ChildItem -LiteralPath $folder -Filter '*.csproj' -File)
$serverProjects = @(if (Test-Path -LiteralPath $serverDir -PathType Container) { Get-ChildItem -LiteralPath $serverDir -Filter '*.csproj' -File })
$projects = @($serverProjects) + @($rootProjects)
$built = $null
if ($projects.Count -gt 1) { throw "mods/$Id has more than one server project." }
if ($projects.Count -eq 1) {
    if (-not (Test-Path -LiteralPath (Join-Path $LocalExileRoot 'src/GameServer.Modding/GameServer.Modding.csproj'))) {
        throw "$LocalExileRoot is not a LocalExile checkout (no src/GameServer.Modding); pass -LocalExileRoot."
    }
    $output = Join-Path $OutFolder "build/$Id"
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
    # ModReleaseOutput moves only the mod's own output (mods/Directory.Build.props) away from the checkout's Mods/Binaries/;
    # a global OutputPath would build LocalExile's projects there too.
    & dotnet build $projects[0].FullName -c Release -nologo -v:minimal "-p:LocalExileRoot=$LocalExileRoot" "-p:ModReleaseOutput=$output/"
    if ($LASTEXITCODE -ne 0) { throw "The build of $Id failed." }
    if (-not (Test-Path -LiteralPath (Join-Path $output "$Id.dll"))) { throw "The build of $Id made no $Id.dll." }
    # The server's own assemblies and LocalExile's modules are referenced, not shipped: every mod uses the Gateway's. A
    # copy of one in the mod's folder would load as a type of its own. The mod's own assembly is shipped also while
    # LocalExile still has a module of that name (a module that became this mod).
    $server = @(Get-ChildItem -LiteralPath (Join-Path $LocalExileRoot 'Modules') -Filter 'module.json' -File -Recurse |
        ForEach-Object { [IO.Path]::GetFileName((Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).assembly) } |
        Where-Object { $_ -ne "$Id.dll" })
    Get-ChildItem -LiteralPath $output -File |
        Where-Object { $_.Extension -ne '.pdb' -and $_.Name -notlike 'GameServer.*' -and $_.Name -notin $server } |
        Copy-Item -Destination $stage
    # The leagues and world data it brings (mods/Directory.Build.props copies them to the build).
    Get-ChildItem -LiteralPath $output -Directory | Where-Object { $_.Name -in 'Leagues', 'sql' } |
        Copy-Item -Destination $stage -Recurse
    $built = 'project'
} else {
    $rootScripts = @(Get-ChildItem -LiteralPath $folder -Filter '*.cs' -File)
    $serverScripts = @(if (Test-Path -LiteralPath $serverDir -PathType Container) { Get-ChildItem -LiteralPath $serverDir -Filter '*.cs' -File })
    if (-not ($rootScripts.Count + $serverScripts.Count)) { throw "mods/$Id has no scripts and no project." }
    Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -notin 'README.md', 'bin', 'obj', 'Client', 'Server', 'tests' } |
        Copy-Item -Destination $stage -Recurse
    if (Test-Path -LiteralPath $serverDir -PathType Container) {
        foreach ($item in Get-ChildItem -LiteralPath $serverDir -Force | Where-Object { $_.Name -notin 'bin', 'obj' }) {
            $dest = Join-Path $stage $item.Name
            if (Test-Path -LiteralPath $dest) { throw "mods/$Id has duplicate file '$($item.Name)' in both root and Server/." }
            Copy-Item -LiteralPath $item.FullName -Destination $stage -Recurse
        }
    }
    $built = 'script'
}

# The client half, where Waypoint looks for it: the assembly beside mod.json, the payload folder as it is.
if ($manifest.nativeClient) {
    $assembly = [string]$manifest.nativeClient.assembly
    if ($assembly) {
        $clients = @(Get-ChildItem -LiteralPath (Join-Path $folder 'Client') -Filter '*.csproj' -File)
        if ($clients.Count -ne 1) { throw "mods/$Id names the client assembly $assembly and needs one project in its Client folder." }
        if (-not $ClientSdkFeed) { throw "$Id has a client half: pass -ClientSdkFeed, a folder with the LocalExile.Client.Sdk .nupkg." }
        $feed = (Resolve-Path -LiteralPath $ClientSdkFeed).Path
        $output = Join-Path $OutFolder "build/$Id.Client"
        if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
        & dotnet build $clients[0].FullName -c Release -nologo -v:minimal "-p:ClientSdkFeed=$feed" "-p:ModClientOutput=$output/"
        if ($LASTEXITCODE -ne 0) { throw "The build of $Id's client half failed." }
        Copy-Item -LiteralPath (Join-Path $output $assembly) -Destination $stage
    }
    # Only a named folder: the default, client, is the Client project's own folder on Windows.
    if ($manifest.nativeClient.payloadDir) {
        $payloadDest = Join-Path $stage $manifest.nativeClient.payloadDir
        if (-not (Test-Path -LiteralPath $payloadDest)) {
            Copy-Item -LiteralPath (Join-Path $folder $manifest.nativeClient.payloadDir) -Destination $stage -Recurse
        }
    } elseif ($manifest.nativeClient.overlays -or $manifest.nativeClient.datPatches) { throw "mods/$Id brings client files: name their folder in nativeClient.payloadDir." }
}

# The zip, written entry by entry so its paths use '/' on every system.
$zip = Join-Path $OutFolder "$name.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName) {
        $entry = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }

# The release notes: what the mod is, and what it was built against.
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("$($manifest.name) ${version}: $($manifest.description)")
$lines.Add('')
$lines.Add("Install it with Waypoint's Browse panel, or extract ``$name.zip`` into ``Mods/Binaries/$Id/`` of your LocalExile.")
if (@(Get-ChildItem -LiteralPath $stage -Directory | Where-Object { $_.Name -in 'Leagues', 'sql' }).Count) {
    $lines.Add('Then restart the servers: the leagues and world data it brings are read when they start.')
}
if ($built -eq 'project') {
    $commit = (& git -C $LocalExileRoot rev-parse HEAD).Trim()
    $describe = (& git -C $LocalExileRoot describe --tags --always 2>$null)
    $lines.Add('')
    $lines.Add("Built against LocalExile ``$describe`` ([$($commit.Substring(0, 8))](https://github.com/LocalExile/LocalExile/commit/$commit)): it works with that version and later ones until what it uses changes.")
}
$notes = Join-Path $OutFolder "$name.md"
[System.IO.File]::WriteAllText($notes, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))

Write-Host "$zip"
Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { Write-Host "  $($_.FullName.Substring($stage.Length + 1))" }
