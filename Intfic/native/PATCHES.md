# Vendored Interpreters

Built by `build-native.ps1` into `out/`, which is committed. All three
are MIT-licensed; each folder keeps its upstream `LICENSE`.

| Folder    | Upstream                                  | Commit                                     |
|-----------|-------------------------------------------|--------------------------------------------|
| `remglk/` | github.com/erkyrath/remglk                | `7d53a46a9d40d2e569b154e4740e8ac4eee67cb8` |
| `glulxe/` | github.com/erkyrath/glulxe                | `56ab8743bab565de307bd892c555d8d8897ed517` |
| `bocfel/` | github.com/garglk/garglk, `terps/bocfel`  | `5dae68538b4d6661c04e93d6f54e9ebf706fcd35` |

Upstream's tracked files, less what is not built: Glulxe's iOS and Mac
startup, `glulxdump.c`, and its profiler script; RemGlk's
`jsonvalidate.py`. Bocfel is the source files and the licence alone,
since Gargoyle builds it with CMake from the folder above.

# Local changes to re-apply when updating

## 1. RemGlk `rgfref.c`: Windows paths are absolute

`glk_fileref_create_by_prompt` took a name as absolute only when it
began with `/`, so `C:\saves\game` was joined under the working
directory and failed to open. A leading backslash or a drive letter
now counts too, and the scan for an existing suffix stops at a
backslash as well as a slash.

## 2. RemGlk `rgevent.c`: prompted filenames in UTF-8

`gli_select_specialrequest` narrowed the response to Latin-1, with
anything past it a dash. It is now UTF-8 (`alloc_utf_buffer`), which
is what the process's code page is.

## 3. New files

- `winshim.h`, forced into every C file: POSIX names (`random`,
  `bzero`, `timegm`, the `_r` time functions) mapped onto the Windows
  C runtime's. No upstream source is edited for this.
- `utf8.manifest` and `utf8.rc`: the process's active code page is
  UTF-8, so `fopen` and `argv` take any filename.
