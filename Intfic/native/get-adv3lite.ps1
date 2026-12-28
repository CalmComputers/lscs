# Fetches adv3Lite, Eric Eve's TADS 3 library, into native/tadslib/adv3Lite/,
# which is committed. It is under the MIT licence (LICENSE.MD, kept beside
# it). TadsCompiler puts native/tadslib on the compiler's library path, so
# a makefile names it as "-lib adv3Lite/adv3Lite". To move to another
# version, change the commit here and Version in TadsCompiler.cs, run this,
# and commit what it writes.

$ErrorActionPreference = 'Stop'

# 2.2.3.3, of 9 December 2026. Only some versions have a tag.
$commit = '5e7a6cdcad69ea1bf1c0a8eb2af817c9e3693a4e'

$out = Join-Path $PSScriptRoot 'tadslib\adv3Lite'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('adv3lite-' + [Guid]::NewGuid().ToString('N'))
try {
    # What git says on stderr is not always an error.
    $ErrorActionPreference = 'Continue'
    git init --quiet $clone
    git -C $clone fetch --quiet --depth 1 https://github.com/EricEve/adv3lite.git $commit
    if ($LASTEXITCODE -eq 0) { git -C $clone -c advice.detachedHead=false -c core.autocrlf=false checkout --quiet $commit }
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw "git failed ($LASTEXITCODE)" }
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    New-Item -ItemType Directory -Force $out | Out-Null
    # The library, its language, and its extensions; not the manuals.
    Copy-Item (Join-Path $clone '*.t'), (Join-Path $clone '*.tl'), (Join-Path $clone '*.h'), (Join-Path $clone 'LICENSE.MD') $out
    Copy-Item -Recurse (Join-Path $clone 'english'), (Join-Path $clone 'extensions') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

'{0:N0} files, {1:N0} bytes' -f (Get-ChildItem $out -Recurse -File).Count, ((Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum)
