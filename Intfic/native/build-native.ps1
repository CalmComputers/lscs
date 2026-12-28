# Builds the story interpreters into native/out/, which is committed so
# that a plain `dotnet build` needs no C compiler:
#
#   glulxe.exe - Glulx (.ulx, .gblorb), Andrew Plotkin's Glulxe
#   bocfel.exe - Z-code (.z1 to .z8, .zblorb), Chris Spiegel's Bocfel
#   tadsr.exe  - TADS 2 and 3 (.gam, .t3), Michael Roberts' TADS in
#                Gargoyle's Glk port
#   aavm.exe   - Å-machine (.aastory), our own, in aamachine/
#
# All are linked against RemGlk, which turns the Glk calls an
# interpreter makes into JSON on stdout and reads input as JSON on
# stdin; Intfic's RemGlk world speaks that protocol. Run this after
# changing anything under native/, and commit what it writes.
#
# Needs MSYS2's clang64 environment (clang, clang++, llvm-ar,
# windres). The binaries link the C and C++ runtimes statically and
# use only the Universal CRT, which is part of Windows 10 and later.
# mingw64's clang does as well, and uses msvcrt.dll, part of every Windows.
#
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin)
#   -Only glulxe, bocfel, tadsr, aavm - build just these

param([string[]]$Only = @('glulxe', 'bocfel', 'tadsr', 'aavm'))

$ErrorActionPreference = 'Stop'

$native = $PSScriptRoot
$bin = if ($env:INTFIC_CLANG64) { $env:INTFIC_CLANG64 } else { 'C:\msys64\clang64\bin' }
$env:PATH = "$bin;$env:PATH"
$build = Join-Path $native 'build'
$out = Join-Path $native 'out'
New-Item -ItemType Directory -Force $build, $out | Out-Null

function Run($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

$shim = Join-Path $native 'winshim.h'
$common = @('-O2', '-w', '-include', $shim)

# RemGlk, as a static library.
$remglk = Join-Path $native 'remglk'
$objects = foreach ($name in 'main', 'rgevent', 'rgfref', 'rggestal', 'rgdata', 'rgmisc', 'rgauto',
        'rgstream', 'rgstyle', 'rgwin_blank', 'rgwin_buf', 'rgwin_grid', 'rgwin_pair', 'rgwin_graph',
        'rgwindow', 'rgschan', 'rgblorb', 'cgunicod', 'cgdate', 'gi_dispa', 'gi_debug', 'gi_blorb') {
    $object = Join-Path $build "remglk-$name.o"
    Run clang ($common + @('-c', (Join-Path $remglk "$name.c"), '-o', $object))
    $object
}
$library = Join-Path $build 'libremglk.a'
Remove-Item -ErrorAction SilentlyContinue $library
Run llvm-ar (@('rcs', $library) + $objects)

# The UTF-8 code page manifest, linked into each.
$manifest = Join-Path $build 'utf8.o'
Push-Location $native
try { Run windres @('utf8.rc', '-O', 'coff', '-o', $manifest) } finally { Pop-Location }

$link = @('-static', '-s', $manifest, $library)

# The Å-machine, whose warnings are ours to read.
if ($Only -contains 'aavm') {
    Run clang (@('-std=gnu11', '-O2', '-Wall', '-Wextra', '-include', $shim, "-I$remglk",
        (Join-Path $native 'aamachine\aavm.c')) + $link + @('-o', (Join-Path $out 'aavm.exe')))
}

# Glulxe.
if ($Only -contains 'glulxe') {
$glulxe = Join-Path $native 'glulxe'
$sources = foreach ($name in 'main', 'files', 'vm', 'exec', 'funcs', 'operand', 'string', 'glkop',
        'heap', 'serial', 'search', 'accel', 'float', 'gestalt', 'osdepend', 'profile', 'debugger',
        'unixstrt', 'unixautosave') {
    Join-Path $glulxe "$name.c"
}
Run clang ($common + @('-DOS_UNIX', "-I$remglk") + $sources + $link + @('-o', (Join-Path $out 'glulxe.exe')))
}

# Bocfel.
if ($Only -contains 'bocfel') {
$bocfel = Get-ChildItem (Join-Path $native 'bocfel') -Filter *.cpp | ForEach-Object FullName
# Blorb is for its sounds; the pictures that come with it are left out.
Run clang++ (@('-std=c++17', '-O2', '-w', '-DZTERP_GLK', '-DZTERP_GLK_UNIX', '-DZTERP_OS_WIN32',
    '-DZTERP_GLK_BLORB', '-DZTERP_NO_ARCTURUS', '-DZTERP_NO_V6', "-I$remglk") +
    $bocfel + $link + @('-o', (Join-Path $out 'bocfel.exe')))
}

# TADS. The sources are the port's own list, upstream's glk\CMakeLists.txt.
# That defines DMSDOS and DT_WIN32 for Windows, where the code asks for
# MSDOS and T_WIN32: without those a "C:\" path is taken as relative and
# no TADS 3 save can be written. It also calls methods on null and asks
# them whether "this" is, which clang drops unless told not to. C++11, since the code says "register".
if ($Only -contains 'tadsr') {
$tads = Join-Path $native 'tads'
$folder = ''
$sources = foreach ($line in Get-Content (Join-Path $tads 'glk\CMakeLists.txt')) {
    if ($line -match '^add_sources\(tadsr "([^"]+)"') { $folder = $Matches[1] }
    elseif ($folder) {
        foreach ($name in [regex]::Matches($line, '[a-z0-9_]+\.(cpp|cc|c)\b')) { Join-Path (Join-Path 'glk' $folder) $name.Value }
        if ($line.TrimEnd().EndsWith(')')) { $folder = '' }
    }
}
if ($sources.Count -lt 100) { throw "Only $($sources.Count) TADS sources found in glk\CMakeLists.txt" }
$options = $common + @("-I$remglk", '-Iglk', '-Itads2', '-Itads3', '-DGLK', '-DGLK_TIMERS', '-DGLK_UNICODE',
    '-DTC_TARGET_T3', '-DRUNTIME', '-DVMGLOB_STRUCT', '-DMSDOS', '-DT_WIN32',
    '-fno-delete-null-pointer-checks')
Push-Location $tads
try {
    $objects = foreach ($source in $sources) {
        $object = Join-Path $build ('tads-' + ($source -replace '[\\/.]+', '_') + '.o')
        if ($source.EndsWith('.c')) { Run clang ($options + @('-std=gnu11', '-c', $source, '-o', $object)) }
        else { Run clang++ ($options + @('-std=gnu++11', '-c', $source, '-o', $object)) }
        $object
    }
} finally { Pop-Location }
Run clang++ ($objects + $link + @('-o', (Join-Path $out 'tadsr.exe')))
}

Get-ChildItem $out | ForEach-Object { "{0}  {1:N0} bytes" -f $_.Name, $_.Length }
