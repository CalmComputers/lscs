# Builds the TADS 3 compiler into native/t3make/, which is committed, with
# its library, its headers, and its licence:
#
#   t3make.exe - Michael Roberts' compiler, from FrobTADS
#
# TADS's own licence, not the GPL, covers it (PATCHES.md), so the source
# is fetched here rather than kept in this repository, and none of
# native/tads goes into it. Nothing upstream is edited: what Windows
# needs is in t3make-port/. To move to another version, change the commit,
# run this, commit what it writes, and change TadsCompiler.Version.
#
# Needs git, and MSYS2's clang64 environment as build-native.ps1 does.
#
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin)

$ErrorActionPreference = 'Stop'

$commit = '05c44ba1876b3ff94b9044b0a3f1f62f6d1a252b'

$native = $PSScriptRoot
$bin = if ($env:INTFIC_CLANG64) { $env:INTFIC_CLANG64 } else { 'C:\msys64\clang64\bin' }
$env:PATH = "$bin;$env:PATH"
$port = Join-Path $native 't3make-port'
$out = Join-Path $native 't3make'
$clone = Join-Path ([IO.Path]::GetTempPath()) ('frobtads-' + [Guid]::NewGuid().ToString('N'))

function Run($exe, [string[]]$arguments) {
    # git and clang talk on stderr when nothing is wrong.
    $ErrorActionPreference = 'Continue'
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

try {
    Run git @('-c', 'core.autocrlf=false', 'clone', '--quiet', '--no-checkout', 'https://github.com/realnc/frobtads.git', $clone)
    Run git @('-C', $clone, '-c', 'core.autocrlf=false', '-c', 'advice.detachedHead=false', 'checkout', '--quiet', $commit)

    # The lists in FrobTADS's own build: the compiler's, and the ones it
    # shares. ostzposix.c is Unix's, and oswinport.c stands in for it.
    $sources = foreach ($file in 'CMCommon.cmake', 'CMT3Compiler.cmake') {
        $take = $false
        foreach ($line in Get-Content (Join-Path $clone $file)) {
            if ($line -match '^\s*(COMMON_OBJECTS|TADS3_RC_OBJECTS|TADS3_RC_OBJECTS_ND) OBJECT|^\s*t3make\s*$') { $take = $true }
            elseif ($line -match '^\)') { $take = $false }
            elseif ($take -and $line -match '^\s*((src|tads2|tads3)/[\w/]+\.(cpp|cc|c))\s*$' -and $Matches[1] -ne 'tads2/ostzposix.c') { $Matches[1] }
        }
    }
    if ($sources.Count -lt 100) { throw "Only $($sources.Count) sources found" }

    $objects = Join-Path $clone 'objects'
    New-Item -ItemType Directory $objects | Out-Null
    # It calls methods on null and asks them whether "this" is, a question
    # clang drops unless told: adv3Lite's grammar crashed it.
    $options = @('-O2', '-w', '-fno-strict-aliasing', '-fno-delete-null-pointer-checks', '-fms-extensions', '-include', (Join-Path $port 'posix.h'),
        '-DFROBTADS', '-DTC_TARGET_T3', '-D_M_LE_C11', '-DVMGLOB_VARS', '-DRUNFAST', '-DMSDOS', '-DT_WIN32',
        "-I$port", '-Isrc', '-Itads2', '-Itads3', '-Itads3/unix', '-Itads3/test')
    Push-Location $clone
    try {
        $linked = foreach ($source in @($sources) + (Join-Path $port 'oswinport.c')) {
            $object = Join-Path $objects ((Split-Path $source -Leaf) + '.o')
            $own = if ($source -eq 'src/osportable.cc') {
                # Twice over on Windows, or looking for "/" alone.
                @('-Dos_mkdir=unused_mkdir', '-Dos_rmdir=unused_rmdir', '-Dos_is_file_in_dir=unused_is_file_in_dir')
            } else { @() }
            if ($source.EndsWith('.c')) { Run clang ($options + @('-std=gnu11', '-c', $source, '-o', $object)) }
            else { Run clang++ ($options + $own + @('-std=gnu++14', '-c', $source, '-o', $object)) }
            $object
        }
    } finally { Pop-Location }
    $manifest = Join-Path $objects 'utf8.res.o'
    Push-Location $native
    try { Run windres @('utf8.rc', '-O', 'coff', '-o', $manifest) } finally { Pop-Location }

    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    New-Item -ItemType Directory (Join-Path $out 'charmap') | Out-Null
    Run clang++ (@($linked) + @($manifest, '-static', '-s', '-o', (Join-Path $out 't3make.exe')))
    $tads = Join-Path $clone 'tads3'
    Copy-Item -Recurse (Join-Path $tads 'lib'), (Join-Path $tads 'include') $out
    Copy-Item (Join-Path $tads 'charmap\cmaplib.t3r') (Join-Path $out 'charmap')
    Copy-Item (Join-Path $tads 'LICENSE.TXT'), (Join-Path $port 'README.txt') $out
}
finally { if (Test-Path $clone) { Remove-Item -Recurse -Force $clone } }

'{0:N0} files, t3make.exe {1:N0} bytes' -f (Get-ChildItem $out -Recurse -File).Count, (Get-Item (Join-Path $out 't3make.exe')).Length
