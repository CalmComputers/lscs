# Fetches PunyInform, Fredrik Ramsberg and Johan Berntsson's Inform 6
# library for the Z-machine, into native/punyinform/, which is committed.
# It is under the MIT licence (LICENSE, kept beside it). Its parser.h and
# grammar.h have the standard library's names, so it is a folder of its
# own, which the compiler is pointed at for a game that includes puny.h
# (GameCompiler). To move to another release, change the tag and the
# commit it names, run this, and commit what it writes.

$ErrorActionPreference = 'Stop'

$tag = 'v6_9'
$commit = 'a2d0178e6e1e30b602cbcfe510ad6acbe87c6365'

$out = Join-Path $PSScriptRoot 'punyinform'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('punyinform-' + [Guid]::NewGuid().ToString('N'))
try {
    $ErrorActionPreference = 'Continue'
    git -c advice.detachedHead=false -c core.autocrlf=false clone --quiet --depth 1 --branch $tag https://github.com/johanberntsson/PunyInform.git $clone
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw "git clone failed ($LASTEXITCODE)" }
    $got = git -C $clone rev-parse HEAD
    if ($got -ne $commit) { throw "$tag is $got, not $commit" }
    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item (Join-Path $out '*')
    Copy-Item (Join-Path $clone 'lib\*.h'), (Join-Path $clone 'LICENSE') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

Get-ChildItem $out | ForEach-Object { '{0}  {1:N0} bytes' -f $_.Name, $_.Length }
