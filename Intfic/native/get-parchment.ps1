# Fetches Parchment, Dannii Willis's web player for interactive fiction,
# into native/parchment/, which is committed. A game exported as a web
# page is this page with the game in it (WebPage.cs).
#
# The release is one page with five interpreters. We keep Glulxe, the one
# an Inform 7 game for Glulx needs. The page that is left is under the MIT
# licence, as is what it is made of, and the licence goes in the page
# itself, since every export is a copy. To move to another release, change
# the version, its date, and the hash, run this, export a game with sounds
# and try it in a browser, and commit what it writes.

$ErrorActionPreference = 'Stop'

$version = '2026.8.23'
$asset = 'parchment-single-file-2026-08-23.zip'
$hash = '2183F9AABBE9F31E13846A674B68DA1C7E4C0AB7B6017FFCFED169354A31B86F'
$keep = 'glulxe'

$from = "https://github.com/curiousdannii/parchment/releases/download/$version/$asset"
$licence = "https://raw.githubusercontent.com/curiousdannii/parchment/$version/LICENSE"
$out = Join-Path $PSScriptRoot 'parchment'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('parchment-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temp | Out-Null
try {
    $zip = Join-Path $temp $asset
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing $from -OutFile $zip
    $got = (Get-FileHash -Algorithm SHA256 $zip).Hash
    if ($got -ne $hash) { throw "$asset is $got, not $hash" }
    Expand-Archive $zip $temp
    Invoke-WebRequest -UseBasicParsing $licence -OutFile (Join-Path $temp 'LICENSE')

    $utf8 = New-Object Text.UTF8Encoding $false
    $page = [IO.File]::ReadAllText((Join-Path $temp 'parchment.html'), $utf8)
    $terms = [IO.File]::ReadAllText((Join-Path $temp 'LICENSE'), $utf8).Trim()

    # One replacement, which has to be made: a new release may be laid out
    # in another way.
    function Edit-Page([string]$pattern, [string]$with, [int]$times = 1) {
        $found = [regex]::Matches($script:page, $pattern).Count
        if ($found -ne $times) { throw "$found, not $times, of $pattern" }
        $script:page = [regex]::Replace($script:page, $pattern, $with.Replace('$', '$$'))
    }

    # The other four interpreters, each a .wasm and a .js.
    Edit-Page "<script type=""text/plain(;gzip)?"" id=""(?!$keep\.)[\w-]+\.(wasm|js)"">[^<]*(<(?!/script>)[^<]*)*</script>\s*" '' 8
    # What it says before a game is chosen, and with no JavaScript. The page
    # always has its game, so it is loading from the start.
    Edit-Page '(?s)<div id="about">.*?</noscript>.*?</div>' '<noscript><p>This game needs JavaScript. Please enable it in your browser.</p></noscript>'
    Edit-Page '<div id="loadingpane" style="display:none;">' '<div id="loadingpane">'
    # The picture is only a spinner, and has nothing to tell a screen reader.
    Edit-Page '"alt","Cover art"' '"alt",""'
    Edit-Page ' alt="Cover art"' ' alt=""'
    # Where the game goes: WebPage.cs looks for these two.
    Edit-Page '<title>[^<]*</title>' '<title>[TITLE]</title>'
    Edit-Page '(?s)<script>parchment_options = \{.*?\}</script>' '[GAME]'
    # Below the character set, which has to be near the top.
    Edit-Page '<meta charset="utf-8">' "<meta charset=""utf-8"">`n<!-- This page plays a game with Parchment $version, https://github.com/curiousdannii/parchment`n`n$terms`n-->"

    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item (Join-Path $out '*')
    [IO.File]::WriteAllText((Join-Path $out 'parchment.html'), $page, $utf8)
    [IO.File]::WriteAllText((Join-Path $out 'LICENSE'), $terms + "`n", $utf8)
}
finally { Remove-Item -Recurse -Force $temp }

Get-ChildItem $out | ForEach-Object { '{0}  {1:N0} bytes' -f $_.Name, $_.Length }
