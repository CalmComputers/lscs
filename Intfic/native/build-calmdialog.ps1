# Builds the CalmDialog compiler into native/calmdialog/, with its standard
# library, the debugging extension, and their licence. CalmDialog is private,
# so that folder is not committed, and is left out of a published Intfic,
# which then has no IDE for it:
#
#   dialogc.exe - our fork of Dialog's compiler, which makes Glulx stories
#   dgserve.exe - its evaluator, which plays a game from its source for the
#                 debug tools
#
# It is under Dialog's two-clause BSD licence (license.txt). The source is the
# checkout beside this repository, whatever is in it: run this on each machine,
# and after a change there, then build Intfic. Games already begun keep the
# library they were given. To work, the compiler needs Inform 6, which is in
# native/inform/ (build-inform.ps1).
#
# Needs MSYS2's clang64 environment as build-native.ps1 does, or its mingw64.
#
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin)

$ErrorActionPreference = 'Stop'

$native = $PSScriptRoot
$bin = if ($env:INTFIC_CLANG64) { $env:INTFIC_CLANG64 } else { 'C:\msys64\clang64\bin' }
$env:PATH = "$bin;$env:PATH"
$out = Join-Path $native 'calmdialog'
$repo = Join-Path $native '..\..\..\calmdialog'
if (-not (Test-Path (Join-Path $repo 'src\Makefile'))) { throw "CalmDialog has to be in a folder named calmdialog beside this repository" }
$repo = (Resolve-Path $repo).Path
$source = Join-Path $repo 'src'
$work = Join-Path ([IO.Path]::GetTempPath()) ('calmdialog-' + [Guid]::NewGuid().ToString('N'))

function Run($exe, [string[]]$arguments) {
    # clang talks on stderr when nothing is wrong.
    $ErrorActionPreference = 'Continue'
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

try {
    New-Item -ItemType Directory -Force $work, $out | Out-Null
    $makefile = Get-Content (Join-Path $source 'Makefile')
    $version = [regex]::Match(($makefile -match '^DIALOG_VERSION\s*=')[0], '=\s*(\S+)').Groups[1].Value

    # The runtime of every story, as a string in a C file.
    $embed = Join-Path $work 'embed.exe'
    Run clang @('-O1', '-w', (Join-Path $source 'embed.c'), '-static', '-o', $embed)
    $runtime = Join-Path $work 'runtime_glulx.c'
    # Redirected by cmd, since PowerShell would change the bytes.
    cmd /c "`"`"$embed`" runtime_glulx < `"$(Join-Path $source 'runtime_glulx.inf')`" > `"$runtime`"`""
    if ($LASTEXITCODE -ne 0 -or (Get-Item $runtime).Length -eq 0) { throw 'The runtime could not be embedded' }

    $manifest = Join-Path $work 'utf8.o'
    Push-Location $native
    try { Run windres @('utf8.rc', '-O', 'coff', '-o', $manifest) } finally { Pop-Location }
    # Through a file, since Windows PowerShell drops the quotes that a
    # string in a -D needs.
    $define = Join-Path $work 'version.h'
    [IO.File]::WriteAllText($define, "#define VERSION `"$version`"`n")
    foreach ($program in 'dialogc', 'dgserve') {
        # The list is the makefile's own.
        $line = $makefile | Where-Object { $_ -match "^$($program)_OBJS\s*=" }
        $files = foreach ($name in [regex]::Matches($line, '\w+(?=\.o\b)')) {
            if ($name.Value -eq 'runtime_glulx') { $runtime } else { Join-Path $source "$($name.Value).c" }
        }
        if ($files.Count -lt 15) { throw "Only $($files.Count) sources found for $program" }
        # A deeply nested game recurses deeply: as much stack as Unix gives.
        Run clang (@('-std=gnu11', '-O2', '-w', '-I', $source, '-include', $define) + $files +
            @($manifest, '-static', '-s', '-Wl,--stack,8388608', '-o', (Join-Path $out "$program.exe")))
    }
    Copy-Item (Join-Path $repo 'stdlib.cd'), (Join-Path $repo 'stddebug.cd'), (Join-Path $repo 'license.txt') $out
}
finally { if (Test-Path $work) { Remove-Item -Recurse -Force $work } }

Get-ChildItem $out | ForEach-Object { '{0}  {1:N0} bytes' -f $_.Name, $_.Length }
