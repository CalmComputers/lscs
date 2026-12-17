# Builds the story interpreters into native/out/, which is committed so
# that a plain `dotnet build` needs no C compiler:
#
#   glulxe.exe - Glulx (.ulx, .gblorb), Andrew Plotkin's Glulxe
#   bocfel.exe - Z-code (.z1 to .z8, .zblorb), Chris Spiegel's Bocfel
#
# Both are linked against RemGlk, which turns the Glk calls an
# interpreter makes into JSON on stdout and reads input as JSON on
# stdin; Intfic's RemGlk world speaks that protocol. Run this after
# changing anything under native/, and commit what it writes.
#
# Needs MSYS2's clang64 environment (clang, clang++, llvm-ar,
# windres). The binaries link the C and C++ runtimes statically and
# use only the Universal CRT, which is part of Windows 10 and later.
#
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin)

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

# The UTF-8 code page manifest, linked into both.
$manifest = Join-Path $build 'utf8.o'
Push-Location $native
try { Run windres @('utf8.rc', '-O', 'coff', '-o', $manifest) } finally { Pop-Location }

$link = @('-static', '-s', $manifest, $library)

# Glulxe.
$glulxe = Join-Path $native 'glulxe'
$sources = foreach ($name in 'main', 'files', 'vm', 'exec', 'funcs', 'operand', 'string', 'glkop',
        'heap', 'serial', 'search', 'accel', 'float', 'gestalt', 'osdepend', 'profile', 'debugger',
        'unixstrt', 'unixautosave') {
    Join-Path $glulxe "$name.c"
}
Run clang ($common + @('-DOS_UNIX', "-I$remglk") + $sources + $link + @('-o', (Join-Path $out 'glulxe.exe')))

# Bocfel.
$bocfel = Get-ChildItem (Join-Path $native 'bocfel') -Filter *.cpp | ForEach-Object FullName
Run clang++ (@('-std=c++17', '-O2', '-w', '-DZTERP_GLK', '-DZTERP_GLK_UNIX', '-DZTERP_OS_WIN32', "-I$remglk") +
    $bocfel + $link + @('-o', (Join-Path $out 'bocfel.exe')))

Get-ChildItem $out | ForEach-Object { "{0}  {1:N0} bytes" -f $_.Name, $_.Length }
