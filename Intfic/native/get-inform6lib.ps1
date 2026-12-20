# Fetches the Inform 6 standard library into native/inform6lib/, which
# is committed. To move to another release, change the tag and the
# commit it names, run this, and commit what it writes.

$ErrorActionPreference = 'Stop'

$tag = '6.12.8'
$commit = '4f68343268c3ae96a429b7b334ccd80ba759239e'

$out = Join-Path $PSScriptRoot 'inform6lib'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('inform6lib-' + [Guid]::NewGuid().ToString('N'))
try {
    # --quiet still warns of the detached head on stderr, which is fine.
    $ErrorActionPreference = 'Continue'
    git -c advice.detachedHead=false -c core.autocrlf=false clone --quiet --depth 1 --branch $tag https://gitlab.com/DavidGriffith/inform6lib.git $clone
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw "git clone failed ($LASTEXITCODE)" }
    $got = git -C $clone rev-parse HEAD
    if ($got -ne $commit) { throw "$tag is $got, not $commit" }
    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item (Join-Path $out '*')
    Copy-Item (Join-Path $clone '*.h') $out
    Copy-Item (Join-Path $clone 'COPYING'), (Join-Path $clone 'ARTISTIC') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

Get-ChildItem $out | ForEach-Object { '{0}  {1:N0} bytes' -f $_.Name, $_.Length }
