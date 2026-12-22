# Publishes to this repository's GitHub releases, which is where
# Lightspeed is downloaded from and where its "Get programs" looks.
#
#   .\build\publish.ps1 -Programs artifacts\wikipedia-1.0.1.lsi, ..\slate\x.lsi
#       Put packages in the standing "programs" release and list them in
#       its programs.json. Programs not named stay as they are, so one
#       machine need not hold every package.
#   .\build\publish.ps1 -Shell 0.4.0
#       Build Lightspeed and release it as v0.4.0, the latest release.
#
# Needs gh, signed in. docs\architecture.md, section 4.6.
param(
    [string[]]$Programs = @(),
    [string]$Shell = ""
)
$ErrorActionPreference = "Stop"
$repo = "CalmComputers/lscs"
$root = Split-Path $PSScriptRoot
$stage = Join-Path $root "artifacts\publish"

function Assert-Success([string]$what) {
    if ($LASTEXITCODE -ne 0) { throw "$what failed" }
}

if (-not $Programs -and -not $Shell) { throw "Nothing to publish: give -Programs or -Shell" }
if ($Shell -and $Shell -notmatch '^\d+(\.\d+){1,3}$') { throw "$Shell is not a version" }

$tags = @(gh release list -R $repo --limit 1000 --json tagName --jq ".[].tagName")
Assert-Success "Listing releases"
if ($Shell -and $tags -contains "v$Shell") { throw "Lightspeed $Shell is already released" }

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory $stage | Out-Null

if ($Programs) {
    $packages = @($Programs | ForEach-Object { (Resolve-Path $_).Path })
    $index = Join-Path $stage "programs.json"
    $assets = @()
    if ($tags -contains "programs") {
        $assets = @(gh release view programs -R $repo --json assets --jq ".assets[].name")
        Assert-Success "Listing published programs"
        if ($assets -contains "programs.json") {
            gh release download programs -R $repo --pattern programs.json --dir $stage
            Assert-Success "Fetching the index"
        }
    }
    dotnet run --project (Join-Path $root "Tools\Pack") -- index $index @packages
    Assert-Success "Indexing"

    # PowerShell 5.1 hands a JSON list down the pipe as one object
    # unless it is stored first.
    $listed = Get-Content -Raw -Encoding UTF8 $index | ConvertFrom-Json
    $notes = Join-Path $stage "notes.md"
    $lines = @("Lightspeed installs and updates these itself: Settings, Get programs. To install one by hand, open its .lsi file in Lightspeed.", "")
    $lines += $listed | ForEach-Object { "- [$($_.name) $($_.version)]($($_.download_url)): $($_.description)" }
    [IO.File]::WriteAllLines($notes, $lines)

    if ($tags -notcontains "programs") {
        gh release create programs -R $repo --title "Programs" --notes-file $notes --latest=false
        Assert-Success "Creating the programs release"
    }
    # The packages before the index that lists them, and the packages
    # it no longer lists last, so the index never names a missing file.
    gh release upload programs -R $repo --clobber @packages
    Assert-Success "Uploading packages"
    gh release upload programs -R $repo --clobber $index
    Assert-Success "Uploading the index"
    gh release edit programs -R $repo --notes-file $notes
    Assert-Success "Updating the release notes"
    $current = @($listed | ForEach-Object { "$($_.key)-$($_.version).lsi" })
    foreach ($old in $assets | Where-Object { $_ -like "*.lsi" -and $current -notcontains $_ }) {
        gh release delete-asset programs $old -R $repo --yes
        Assert-Success "Removing $old"
    }
}

if ($Shell) {
    $project = Join-Path $root "Lightspeed"
    $output = Join-Path $project "bin\Release\net10.0\win-x64\publish"
    if (Test-Path $output) { Remove-Item -Recurse -Force $output }
    dotnet publish $project
    Assert-Success "Building Lightspeed"
    Copy-Item (Join-Path $root "LICENSE") $output
    # The same name in every release, so releases/latest/download/Lightspeed.zip
    # is always the newest.
    $zip = Join-Path $stage "Lightspeed.zip"
    Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip
    gh release create "v$Shell" $zip -R $repo --title "Lightspeed $Shell" --latest --notes "Windows x64. Unzip it anywhere and run Lightspeed.exe."
    Assert-Success "Releasing Lightspeed"
}
