# Makes native/inform/phrases.txt, which is committed: what Inform's own
# manual says of each phrase, for F1 in an Inform 7 source.
#
# The manual is resources\Documentation\Writing with Inform.md in the
# fork (Artistic License 2.0, as the rest of it). There a phrase is
#
#   > phrase: {ph_now} now (a condition)
#   >
#   > This phrase makes the condition become true. Examples:
#
# and the symbol in braces is what the compiler's index data calls "doc".
# Here it is a line "=ph_now", and then a line for each paragraph and
# each line of an example, the last being the section it is from.
#
#   INTFIC_INFORM7 - the fork's checkout (default ..\inform7 beside this repository)

$ErrorActionPreference = 'Stop'

$inform = if ($env:INTFIC_INFORM7) { $env:INTFIC_INFORM7 } else { Join-Path $PSScriptRoot '..\..\..\inform7' }
$manual = [IO.File]::ReadAllLines((Join-Path $inform 'resources\Documentation\Writing with Inform.md'))

$out = [Collections.Generic.List[string]]::new()
$chapter = 0; $section = 0; $title = ''; $open = $false; $count = 0

function Close-Phrase {
    if ($script:open) { $out.Add("Writing with Inform, section $script:chapter.$script:section, $script:title") }
    $script:open = $false
}

foreach ($line in $manual) {
    if ($line -cmatch '^(#{1,2}) (.*?)\s*(\{.*)?$') {
        Close-Phrase
        if ($Matches[1] -eq '#') { $chapter++; $section = 0 } else { $section++ }
        $title = $Matches[2] -replace '`', ''
    }
    elseif ($line -cmatch '^> phrase: \{(\w+)\}') {
        Close-Phrase
        $out.Add('=' + $Matches[1])
        $open = $true; $count++
    }
    # A few have no symbol, and so nothing to find them by.
    elseif (-not $line.StartsWith('>') -or $line.StartsWith('> phrase:')) { Close-Phrase }
    elseif ($open) {
        $said = $line.Substring(1)
        $example = $said.StartsWith('     ')
        $said = $said.Trim()
        # An example is as it is written; the rest is Markdown.
        if (-not $example) { $said = ($said -replace '``', '"') -replace '`', '' }
        if ($said) { $out.Add($said) }
    }
}
Close-Phrase
if ($count -lt 400) { throw "Only $count phrases found: has the manual changed?" }

$file = Join-Path $PSScriptRoot 'inform\phrases.txt'
[IO.File]::WriteAllText($file, ($out -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
"phrases.txt  $count phrases, {0:N0} bytes" -f (Get-Item $file).Length
