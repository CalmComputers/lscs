# Brings the Inform 7 compiler into native/inform/, which is committed
# so that a plain `dotnet build` needs no C compiler:
#
#   inform7.exe  - source text to Inform 6, our faster fork
#   inform6.exe  - Inform 6 to a story file
#   inblorb.exe  - a story file and its resources to a blorb
#   library.zip  - the compiler's Internal folder: the Standard Rules,
#                  the kits, and what a release is made from; and our
#                  own extensions, which are in native/informlib/
#   phrases.txt  - what the manual says of each phrase, by
#                  build-phrasebook.ps1
#   standard.json, basic.json - the index of a game with nothing in it,
#                  by build-standard-index.ps1
#
# The compiler is built first, in its own repository (..\inform7, whose
# fork\README.md says how). Run this after building it there, and commit
# what it writes.
#
# The library is one zip because the compiler writes to it: it rebuilds
# a kit whose source looks newer than its binary, and neither git nor a
# copy keeps the times that decide that. Inside a package, whose files
# are hashed at every load, that would read as tampering. Intfic unpacks
# it to its data folder and sets the times itself (InformCompiler.cs).
#
#   INTFIC_INFORM7 - the fork's checkout (default ..\inform7 beside this repository)
#   INTFIC_CLANG64 - the clang64 bin folder (default C:\msys64\clang64\bin).
#                    mingw64 does as well, if clang and llvm-strip are in it

$ErrorActionPreference = 'Stop'

$native = $PSScriptRoot
$inform = if ($env:INTFIC_INFORM7) { $env:INTFIC_INFORM7 } else { Join-Path $native '..\..\..\inform7' }
$bin = if ($env:INTFIC_CLANG64) { $env:INTFIC_CLANG64 } else { 'C:\msys64\clang64\bin' }
$out = Join-Path $native 'inform'
New-Item -ItemType Directory -Force $out | Out-Null

Add-Type -Namespace Intfic -Name Resources -MemberDefinition @'
[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern IntPtr BeginUpdateResourceW(string file, bool deleteExisting);
[DllImport("kernel32", SetLastError = true)]
public static extern bool UpdateResourceW(IntPtr handle, IntPtr type, IntPtr name, ushort language, byte[] data, uint size);
[DllImport("kernel32", SetLastError = true)]
public static extern bool EndUpdateResourceW(IntPtr handle, bool discard);
'@

foreach ($tool in 'inform7', 'inform6', 'inblorb') {
    $exe = Join-Path $out "$tool.exe"
    Copy-Item -Force (Join-Path $inform "$tool\Tangled\$tool.exe") $exe
    & (Join-Path $bin 'llvm-strip.exe') $exe
    if ($LASTEXITCODE -ne 0) { throw "llvm-strip failed on $tool ($LASTEXITCODE)" }
    # The UTF-8 code page, so a project may be in a folder of any name.
    # Not inblorb: it reads its paths from a file inform7 writes in
    # Latin-1, and the system's own code page is the nearer match.
    if ($tool -ne 'inblorb') {
        $manifest = [IO.File]::ReadAllBytes((Join-Path $native 'utf8.manifest'))
        $handle = [Intfic.Resources]::BeginUpdateResourceW($exe, $false)
        if ($handle -eq [IntPtr]::Zero -or
            -not [Intfic.Resources]::UpdateResourceW($handle, [IntPtr]24, [IntPtr]1, 0, $manifest, $manifest.Length) -or
            -not [Intfic.Resources]::EndUpdateResourceW($handle, $false)) { throw "No manifest in $tool" }
    }
}

# Windows' own tar, which writes a zip's names with forward slashes. Our
# own extensions, in informlib, go in among the compiler's.
$zip = Join-Path $out 'library.zip'
Remove-Item -ErrorAction SilentlyContinue $zip
& "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C (Resolve-Path (Join-Path $inform 'inform7')).Path Internal -C (Join-Path $native 'informlib') Internal
if ($LASTEXITCODE -ne 0) { throw "tar failed ($LASTEXITCODE)" }

Copy-Item -Force (Join-Path $inform 'LICENSE') (Join-Path $out 'inform7-licence.txt')
Copy-Item -Force (Join-Path $inform 'inform6\Inform6\licence.txt') (Join-Path $out 'inform6-licence.txt')

& (Join-Path $native 'build-phrasebook.ps1') | Out-Null
& (Join-Path $native 'build-standard-index.ps1') | Out-Null

Get-ChildItem $out | ForEach-Object { "{0}  {1:N0} bytes" -f $_.Name, $_.Length }
