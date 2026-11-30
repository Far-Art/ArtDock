<#
.SYNOPSIS
    Builds a release of ArtDock with Velopack and, with -Publish, publishes it.

.DESCRIPTION
    Publishes the app, packages it with vpk into artifacts\releases, and with -Publish uploads
    it to the public releases repository as a GitHub release. Installed docks find it there when
    someone presses Check for updates. The package holds the setup, the full package, a delta
    from the last published release, and the feed the docks read. Without -Publish the script
    stops after packaging, so the setup can be tried first.

    The version, author, product name, releases repository and install id all come from
    src\ArtDock\ArtDock.csproj, so each is set in one place. Bump <Version> there first:
    GitHub refuses a tag that has been published already, and an installed dock offers only a
    version newer than its own.

    Publishing needs a GitHub token that can write to the releases repository: the one in
    $env:GITHUB_TOKEN, or else the one tools\save-release-token.ps1 saved, encrypted to this
    Windows account. A fine-grained token with Contents: read and write on that one repository
    is enough. Reading the last release, for the delta, needs no token while the repository
    is public.

.PARAMETER Publish
    Upload the release and publish it. Without this, the script only builds it.

.PARAMETER ReleaseNotes
    A Markdown file of what changed, carried in the package without its empty sections. Once
    the release is published, the file is emptied back to its headings for the next one.

.PARAMETER AllowDirty
    Release from a working tree with uncommitted changes. Off by default, because a release
    reports the commit it was built from, and a dirty tree makes that report false.

.EXAMPLE
    .\tools\release.ps1
    Builds the release into artifacts\releases, to try artifacts\releases\*-Setup.exe.

.EXAMPLE
    .\tools\release.ps1 -Publish -ReleaseNotes notes.md
    Builds it and publishes it.
#>
param(
    [switch] $Publish,
    [string] $ReleaseNotes,
    [switch] $AllowDirty
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\ArtDock\ArtDock.csproj'
$icon = Join-Path $root 'src\ArtDock\Assets\ArtDock.ico'
$splash = Join-Path $root 'brand\installer\splash.png'
$artifacts = Join-Path $root 'artifacts'
$buildDir = Join-Path $artifacts 'build'
$publishDir = Join-Path $artifacts 'publish'
$releasesDir = Join-Path $artifacts 'releases'

# Where tools\save-release-token.ps1 keeps the token, encrypted to this Windows account.
$tokenFile = Join-Path $HOME '.artdock\release-token.xml'

# Runs a native command and stops the script if it fails. Without this, PowerShell carries
# on past a failed dotnet or vpk as if nothing had happened.
function Invoke-Native {
    param([string] $What, [scriptblock] $Command)

    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$What failed (exit code $LASTEXITCODE)."
    }
}

# The notes without their empty sections: a heading with nothing under it before the next
# heading of its level or above is left out, so a release with no fixes has no Fixes heading.
function Get-TidyNotes {
    param([string] $Text)

    $lines = $Text -split '\r?\n'
    $keep = New-Object 'bool[]' $lines.Count
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^(#+)\s') {
            $level = $Matches[1].Length
            for ($j = $i + 1; $j -lt $lines.Count; $j++) {
                if ($lines[$j] -match '^(#+)\s') {
                    if ($Matches[1].Length -le $level) { break }
                }
                elseif ($lines[$j].Trim()) {
                    $keep[$i] = $true
                    break
                }
            }
        }
        else {
            $keep[$i] = $true
        }
    }

    $kept = for ($i = 0; $i -lt $lines.Count; $i++) { if ($keep[$i]) { $lines[$i] } }
    return (($kept -join "`n").Trim())
}

# The notes file emptied back to its headings, for the next release's notes, in the line
# endings it was written with.
function Reset-Notes {
    param([string] $Path)

    $text = [System.IO.File]::ReadAllText($Path)
    $newline = if ($text -match "`r`n") { "`r`n" } else { "`n" }
    $headings = @($text -split '\r?\n' | Where-Object { $_ -match '^#+\s' })
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, (($headings -join $newline) + $newline), $utf8)
}

Push-Location $root
try {
    if (-not $AllowDirty -and (git status --porcelain)) {
        throw 'The working tree has uncommitted changes. Commit them first, or pass -AllowDirty.'
    }

    # The variable first, then the saved token. Held here rather than put in $env:, which
    # would outlive the script in the shell that ran it.
    $githubToken = $env:GITHUB_TOKEN
    if (-not $githubToken -and (Test-Path $tokenFile)) {
        $saved = Import-Clixml -Path $tokenFile
        $githubToken = [System.Net.NetworkCredential]::new('', $saved).Password
        Write-Host "Using the token saved in $tokenFile."
    }

    if ($Publish -and -not $githubToken) {
        throw 'Publishing needs a token that can write to the releases repository: in $env:GITHUB_TOKEN, or saved with tools\save-release-token.ps1.'
    }

    if ($ReleaseNotes -and -not (Test-Path $ReleaseNotes)) {
        throw "There are no release notes at $ReleaseNotes."
    }

    # Read before the build, so notes that say nothing stop it before it starts.
    if ($ReleaseNotes) {
        $notes = Get-TidyNotes ([System.IO.File]::ReadAllText((Resolve-Path $ReleaseNotes).Path))
        if (-not ($notes -split '\n' | Where-Object { $_.Trim() -and $_ -notmatch '^#+\s' })) {
            throw "The release notes in $ReleaseNotes say nothing: add what changed first."
        }
    }

    $properties = (dotnet msbuild $project -p:Platform=x64 `
            -getProperty:Version -getProperty:Authors -getProperty:Product `
            -getProperty:ArtDockReleasesRepository -getProperty:ArtDockInstallId |
        ConvertFrom-Json).Properties

    $version = $properties.Version
    $repository = $properties.ArtDockReleasesRepository
    $installId = $properties.ArtDockInstallId

    Write-Host "Releasing $($properties.Product) $version as $installId, to $repository"

    Invoke-Native 'Restoring vpk' { dotnet tool restore }

    # The releases folder goes too. vpk refuses to pack a version it finds there already, so
    # a setup built to try and not published would stop the next build at the same version.
    # Nothing in it is needed: the last published release is downloaded into it again below.
    Remove-Item $buildDir, $publishDir, $releasesDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $releasesDir | Out-Null

    # Built into artifacts rather than bin\x64\Release, which the dock running here holds
    # locked: the build's copy into bin would fail while the dock is up.
    Invoke-Native 'Publishing' {
        dotnet publish $project -c Release -p:Platform=x64 "-p:OutDir=$buildDir" -o $publishDir
    }

    # The last published release, for vpk to make the delta from. Finding none is not an
    # error: the first release has nothing to be a delta from, and installs whole.
    $token = if ($githubToken) { @('--token', $githubToken) } else { @() }
    dotnet vpk download github --repoUrl $repository --outputDir $releasesDir @token
    if ($LASTEXITCODE -ne 0) {
        Write-Warning 'No earlier release could be read, so this one has no delta, and every update to it downloads it whole.'
    }

    # The Start menu and the desktop. A location added here reaches copies already installed
    # too: an update makes the shortcuts its version adds, though never one the user deleted.
    # The splash is the brand's dark lockup, made at 1x by tools/make-brand.py since
    # the setup scales it to the display itself; its progress bar, green unless told, is the
    # magnified icon's blue.
    #
    # The runtime names Windows 11 as the least the setup installs on, and Windows 7, 8 and 8.1
    # are turned away by the setup before anything is installed, in Windows' own error box:
    # "This application requires Windows 11 or later." Velopack builds its setup to run on
    # Windows 7 so that it can. Not Windows 10, though: Velopack compares versions without the
    # build number, which is all that tells Windows 11 (10.0.22000 and on) from 10. The dock
    # says so itself on Windows 10, as it starts (SupportedWindows).
    $pack = @(
        'pack',
        '--packId', $installId,
        '--packVersion', $version,
        '--runtime', 'win11-x64',
        '--packDir', $publishDir,
        '--mainExe', 'ArtDock.exe',
        '--packTitle', $properties.Product,
        '--packAuthors', $properties.Authors,
        '--icon', $icon,
        '--splashImage', $splash,
        '--splashProgressColor', '#4d5cff',
        '--shortcuts', 'Desktop,StartMenuRoot',
        '--outputDir', $releasesDir
    )
    if ($ReleaseNotes) {
        $notesFile = Join-Path $artifacts 'release-notes.md'
        [System.IO.File]::WriteAllText($notesFile, $notes + "`n", (New-Object System.Text.UTF8Encoding($false)))
        $pack += @('--releaseNotes', $notesFile)
    }
    Invoke-Native 'Packaging' { dotnet vpk @pack }

    if (-not $Publish) {
        Write-Host "Built into $releasesDir. Nothing was published; pass -Publish to publish it."
        return
    }

    Invoke-Native 'Publishing the release' {
        dotnet vpk upload github --repoUrl $repository --token $githubToken `
            --outputDir $releasesDir --publish `
            --releaseName "$($properties.Product) $version" --tag "v$version"
    }

    Write-Host "Published $($properties.Product) $version to $repository/releases."

    if ($ReleaseNotes) {
        Reset-Notes (Resolve-Path $ReleaseNotes).Path
        Write-Host "Emptied $ReleaseNotes back to its headings for the next release."
    }
}
finally {
    Pop-Location
}
