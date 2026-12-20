# Fetches adv3Lite, Eric Eve's TADS 3 library, into native/tadslib/adv3Lite/,
# which is committed. It is under the MIT licence (LICENSE.MD, kept beside
# it). TadsCompiler puts native/tadslib on the compiler's library path, so
# a makefile names it as "-lib adv3Lite/adv3Lite". To move to another
# release, change the tag and the commit it names, run this, and commit
# what it writes.

$ErrorActionPreference = 'Stop'

$tag = 'v.2.2.3'
$commit = 'd522a7ef6d63728c63586b4c9356be9635117150'

$out = Join-Path $PSScriptRoot 'tadslib\adv3Lite'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('adv3lite-' + [Guid]::NewGuid().ToString('N'))
try {
    # --quiet still warns of the detached head on stderr, which is fine.
    $ErrorActionPreference = 'Continue'
    git -c advice.detachedHead=false -c core.autocrlf=false clone --quiet --depth 1 --branch $tag https://github.com/EricEve/adv3lite.git $clone
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw "git clone failed ($LASTEXITCODE)" }
    $got = git -C $clone rev-parse HEAD
    if ($got -ne $commit) { throw "$tag is $got, not $commit" }
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    New-Item -ItemType Directory -Force $out | Out-Null
    # The library, its language, and its extensions; not the manuals.
    Copy-Item (Join-Path $clone '*.t'), (Join-Path $clone '*.tl'), (Join-Path $clone '*.h'), (Join-Path $clone 'LICENSE.MD') $out
    Copy-Item -Recurse (Join-Path $clone 'english'), (Join-Path $clone 'extensions') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

'{0:N0} files, {1:N0} bytes' -f (Get-ChildItem $out -Recurse -File).Count, ((Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum)
