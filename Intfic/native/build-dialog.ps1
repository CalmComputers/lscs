# Builds the Dialog compiler into native/dialog/, which is committed, with
# the standard library, the debugging extension, and their licence:
#
#   dialogc.exe - Linus Åkesson's compiler, as the Dialog Project keeps it
#
# It is under the two-clause BSD licence (license.txt), which leaves the
# games it makes alone. The source is fetched here rather than kept in this
# repository, and nothing upstream is edited. To move to another release,
# change the tag, the commit it names, and the version, which is
# DIALOG_VERSION in its src/Makefile, run this, and commit what it writes.
# Games already begun keep the library they were given.
#
# Needs git, and MSYS2's clang64 environment as build-native.ps1 does, or
# its mingw64.
#
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin)

$ErrorActionPreference = 'Stop'

$tag = 'release-1c03-1.2.3'
$commit = '7c865cdcc544a69e759ff40e61dc4d17a76539db'
$version = '1c/03'

$native = $PSScriptRoot
$bin = if ($env:INTFIC_CLANG64) { $env:INTFIC_CLANG64 } else { 'C:\msys64\clang64\bin' }
$env:PATH = "$bin;$env:PATH"
$out = Join-Path $native 'dialog'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('dialog-' + [Guid]::NewGuid().ToString('N'))

function Run($exe, [string[]]$arguments) {
    # git and clang talk on stderr when nothing is wrong.
    $ErrorActionPreference = 'Continue'
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

try {
    Run git @('-c', 'advice.detachedHead=false', '-c', 'core.autocrlf=false', 'clone', '--quiet', '--depth', '1',
        '--branch', $tag, 'https://github.com/Dialog-IF/dialog.git', $clone)
    $got = git -C $clone rev-parse HEAD
    if ($got -ne $commit) { throw "$tag is $got, not $commit" }

    # The list is the makefile's own.
    $source = Join-Path $clone 'src'
    $line = Get-Content (Join-Path $source 'Makefile') | Where-Object { $_ -match '^DIALOGC_OBJS\s*=' }
    $files = foreach ($name in [regex]::Matches($line, '\w+(?=\.o\b)')) { Join-Path $source "$($name.Value).c" }
    if ($files.Count -lt 15) { throw "Only $($files.Count) sources found" }

    $manifest = Join-Path $clone 'utf8.o'
    Push-Location $native
    try { Run windres @('utf8.rc', '-O', 'coff', '-o', $manifest) } finally { Pop-Location }
    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item (Join-Path $out '*')
    # Through a file, since Windows PowerShell drops the quotes that a
    # string in a -D needs.
    $define = Join-Path $clone 'version.h'
    [IO.File]::WriteAllText($define, "#define VERSION `"$version`"`n")
    # A deeply nested game recurses deeply: as much stack as Unix gives.
    Run clang (@('-std=gnu11', '-O2', '-w', '-include', $define) + $files +
        @($manifest, '-static', '-s', '-Wl,--stack,8388608', '-o', (Join-Path $out 'dialogc.exe')))
    Copy-Item (Join-Path $clone 'stdlib.dg'), (Join-Path $clone 'stddebug.dg'), (Join-Path $clone 'license.txt') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

Get-ChildItem $out | ForEach-Object { '{0}  {1:N0} bytes' -f $_.Name, $_.Length }
