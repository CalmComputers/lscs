# Makes native/inform/standard.json and basic.json, which are committed:
# what Inform knows of a game with nothing in it, by the Standard Rules
# and by Basic Inform alone. They are the index of a game that has not
# been compiled yet (GameIndex.Standard), so that its author has Inform's
# own names and phrases from the start.
#
# They come from the inform7.exe and library.zip in native/inform, and
# are of that library: make them again when it changes, as
# build-inform.ps1 does. A test says when they are not the same.

$ErrorActionPreference = 'Stop'

$out = Join-Path $PSScriptRoot 'inform'
$work = Join-Path ([IO.Path]::GetTempPath()) "intfic-index-$PID"
New-Item -ItemType Directory $work | Out-Null
try {
    & "$env:SystemRoot\System32\tar.exe" -x -f (Join-Path $out 'library.zip') -C $work
    if ($LASTEXITCODE -ne 0) { throw "tar failed ($LASTEXITCODE)" }
    # A kit that looks older than its source would be built again.
    Get-ChildItem -Recurse -Filter *.interb $work | ForEach-Object { $_.LastWriteTime = [DateTime]::Now }

    $plain = [Text.UTF8Encoding]::new($false)
    $games = @(
        @{ Name = 'standard'; Source = "The Standard Place is a room."; Options = @() },
        @{ Name = 'basic'; Source = "To begin: say `"x`"."; Options = @('-basic') })
    foreach ($game in $games) {
        $project = Join-Path $work "$($game.Name).inform"
        New-Item -ItemType Directory (Join-Path $project 'Source'), (Join-Path $project 'Build') | Out-Null
        [IO.File]::WriteAllText((Join-Path $project 'uuid.txt'), '00000000-0000-0000-0000-000000000000', $plain)
        [IO.File]::WriteAllText((Join-Path $project 'Source\story.ni'), "`"Standard`"`n`n$($game.Source)`n", $plain)
        $json = Join-Path $work "$($game.Name).json"
        & (Join-Path $out 'inform7.exe') -internal (Join-Path $work 'Internal') -no-progress -no-index -silence '-format=Inform6/32' $game.Options -index-data $json -project $project
        if ($LASTEXITCODE -ne 0) { throw "inform7 failed on $($game.Name) ($LASTEXITCODE)" }

        # The folders here are nobody else's business.
        $text = [IO.File]::ReadAllText($json)
        $text = $text -replace '"[^"]*\\\\(Internal\\\\Extensions\\\\[^"]*)"', '"\\$1"' -replace '"[^"]*\\\\Source\\\\story\.ni"', '"\\story.ni"'
        if ($text.Contains("intfic-index-$PID")) { throw "$($game.Name).json still says where it was made" }
        $file = Join-Path $out "$($game.Name).json"
        [IO.File]::WriteAllText($file, $text, $plain)
        "{0}.json  {1:N0} bytes" -f $game.Name, (Get-Item $file).Length
    }
}
finally { Remove-Item -Recurse -Force $work }
