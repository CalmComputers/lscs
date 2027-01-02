# Vendored Interpreters

Built by `build-native.ps1` into `out/`, which is committed. RemGlk,
Git, and Bocfel are MIT-licensed; each folder keeps its upstream
`LICENSE`. TADS is under the GPL, version 2 (`tads/COPYING`): its own
`LICENSE.TXT` files are stricter, and upstream's `README.md` records the
permission given to Gargoyle, which this copy descends from. It is only ever
a program of its own, never linked into anything of ours.

| Folder    | Upstream                                  | Commit                                     |
|-----------|-------------------------------------------|--------------------------------------------|
| `remglk/` | github.com/erkyrath/remglk                | `7d53a46a9d40d2e569b154e4740e8ac4eee67cb8` |
| `git/`    | github.com/DavidKinder/Git                | `a38d16fc9695404716a5bb8a1c70a5dc7d229ad0` |
| `bocfel/` | github.com/garglk/garglk, `terps/bocfel`  | `5dae68538b4d6661c04e93d6f54e9ebf706fcd35` |
| `tads/`   | github.com/tads-intfic/tads-runner        | `a12dedef9afcbd508be7a2e99a3e16f39734c332` |

`aamachine/` has no upstream: `aavm.c` is ours, an Å-machine written for Glk
to the specification at github.com/dialog-if/aamachine, version 1.1, and
checked against that project's own engine. Its `LICENSE` has their terms, BSD
with two clauses. `build-native.ps1 -Only aavm` builds it alone, and the same
goes for the others by name. The `aavm.exe` and `glulx-git.exe` here were
built with MSYS2's mingw64, by setting `INTFIC_CLANG64` to its `bin` folder;
the others were built with clang64.

Upstream's tracked files, less what is not built: Git's Unix and Windows
startup, its Makefile, and its Windows project; RemGlk's
`jsonvalidate.py`. Bocfel is the source files and the licence alone,
since Gargoyle builds it with CMake from the folder above. TADS is the files
its Glk port compiles and the headers they read, by `clang -MM`, with its
licences and `glk/CMakeLists.txt`, whose list of sources the build script
reads.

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

## 3. TADS `glk/osmisc.c`: filenames in UTF-8

`os_get_charmap` gave ASCII for filenames, so TADS 3 could not save under a
name with any other character in it, or in a folder with one. It gives UTF-8,
the process's code page.

Not a change to the source, but needed with it: the build defines `MSDOS` and
`T_WIN32`, where upstream's `glk/CMakeLists.txt` defines `DMSDOS` and
`DT_WIN32` on Windows, which nothing reads. Without them `C:\` is not seen as
the start of a full path, and every TADS 3 save fails. It also passes
`-fno-delete-null-pointer-checks`, as `build-t3make.ps1` does: the TADS
compiler, part of which is in the interpreter, calls a method on null and
asks whether `this` is, a test clang otherwise removes.

## 4. RemGlk: sound

Upstream has no sound. `rgschan.c` is ours: channels that only report what is
done to them, for the display to play. An update has `schannels` when there is
anything to say, a list in order of `{"id", "op"}`, where the op is `play`
(with `snd`, a number in the story's blorb, `repeats`, -1 for ever, and
`notify`), `volume` (`vol`, of 65536, `dur` in milliseconds, `notify`), `stop`,
`pause`, `unpause`, or `destroy`. There are two new inputs, which become Glk's
events: `{"type":"sound","gen","snd","notify"}` when a sound with a `notify`
ends, and `{"type":"volume","gen","notify"}`. All of it is off, and
`gestalt_Sound` 0, unless `support` in `init` has `"sound"`. MOD is not
supported, and `gestalt_SoundMusic` says so.

The rest of it is in `rgdata.c`/`.h` (printing, and reading the inputs),
`rgevent.c` (the events), `rggestal.c`, `rgmisc.c` (channels in the
dispatch layer), and `remglk.h`. `remglk_sound_tag` puts an object in a
second list, `soundtags`, for TADS.

Bocfel is built with `ZTERP_GLK_BLORB` for this, and with
`ZTERP_NO_ARCTURUS` and `ZTERP_NO_V6`, since the pictures that come with it
are of no use here.

## 5. TADS: SOUND tags

The text-only HTML parsers took only `ALT` from a `<SOUND>` tag. Each tag now
also goes out in `soundtags`, whole, as an object of its attributes, and the
display does the layers and finds the files. `glk/ossound.c` and `.h` are
ours, and in `glk/CMakeLists.txt`. They are called from `tads2/output.c`, for
`G_std_disp` alone, and `tads3/vmconhmp.cpp` and `vmconsol.h`, for the main
window alone: the log has a copy of every tag. In `glk/osglk.c`, `oscls`
cancels every sound, as HTML TADS does, and `os_get_sysinfo` says that WAV,
MPEG, and Ogg can be played, and MIDI can't.

## 6. Git: startup of our own

The only edits to upstream files are for the debug tools (7). The commit is a little past 1.3.8, for its fixes to
bugs that could crash it. `git/startup.c` is ours and replaces `git_unix.c`. A
fatal error is shown in the story's window, after the text of its turn, which
upstream loses. `--cache` and `--undo` set the two buffers, in megabytes:

- The cache, of translated code, is 16; upstream's is a quarter of one. In 181
  turns of Counterfeit Monkey, 1 took 0.89 seconds, and 4, 16, and 64 all took
  about 0.71. Glulxe took 3.7 to 4.1. All of it is written at the start, so more
  would cost memory and time for nothing.
- Undo is 128; upstream's is 2. A turn of the same game takes something over a
  tenth of a megabyte, and only when it is played. Glulxe kept 8 turns.

It passes Andrew Plotkin's `glulxercise.ulx`, and each of Git and Glulxe loads
the other's saves.

## 7. RemGlk, Bocfel, and Git: the debug tools

`rgdebug.h` is ours. A `{"type":"debug","id",...}` is a question and not an
input: it has no generation, `data_event_read` in `rgdata.c` answers it
wherever the library is waiting, and the answer is a `debug` with the same ID.
An interpreter gives RemGlk a function that answers, and from then on every
update has `"debug":true`. The display must not ask until it has seen that, as
upstream's RemGlk ends the game at a message without a generation. Bocfel
and Git have one; the others were not rebuilt for this, and need not be.

`inspect/inspect.hpp` is ours, and is nearly all of it, for both: the questions
are listed at its top. Each interpreter's own `inspect.cpp` is how its format
keeps things.

In Git, `startup.c` calls `initInspect`. `terp.c` fills the stack with a marker
before the game starts, so the most that has been used can be seen afterwards,
and has `gStackBase` and `gStackSize`. `saveundo.c` has `undoFigures`, and
`compiler.c` has `cacheFigures`. All are declared in `git.h`. None costs anything
while a game runs.

In Bocfel, `inspect.cpp` and `.h` are ours. `zterp.cpp` calls `init_inspect` before `process_loop`.
`stack.cpp` and `.h` have `stack_figures`, and `push_stack` and `add_frame` keep
the most of each stack that has been used.

## 8. New files

- `winshim.h`, forced into every C file: POSIX names (`random`,
  `bzero`, `timegm`, the `_r` time functions) mapped onto the Windows
  C runtime's, and `timespec_get` where the runtime is the older one, as
  mingw64's is. No upstream source is edited for this.
- `utf8.manifest` and `utf8.rc`: the process's active code page is
  UTF-8, so `fopen` and `argv` take any filename.

# The Dialog Compiler

`dialog/` is built by `build-dialog.ps1` from github.com/Dialog-IF/dialog,
release 1c/03 with library 1.2.3, at the commit the script names. It is
committed as built: `dialogc.exe`, `stdlib.dg`, `stddebug.dg`, and the
licence, BSD with two clauses, which leaves the games it makes alone. Nothing
of it is changed.

Nothing of ours, here or in `aamachine/`, is ever to be sent to the Dialog
Project. It takes no contributions made with an LLM, and this was made with
one. That is their decision and we respect it. There is a practical reason
too: feelings about AI run high, and Viv would be incinerated by the drama.
If you came across this repository and are worried that AI code is on its way
upstream, it isn't. Should something here turn out to be really useful to
Dialog, Viv will write a version by hand and send that.

`calmdialog/` is built by `build-calmdialog.ps1` from CalmDialog, our fork of
it, where there is a checkout of that. The fork is private, so the folder is
neither committed nor published.

# The TADS 3 Compiler

`t3make/` is built by `build-t3make.ps1` from github.com/realnc/frobtads,
commit `05c44ba1876b3ff94b9044b0a3f1f62f6d1a252b`, which the script fetches.
It is committed as built: `t3make.exe`, the whole library and headers, the
character maps, the licence, and a note of whose it is.

It is not under the GPL. The permission that covers `tads/` is for the
runtime and the parts of the compiler the runtime uses, so the compiler is
under the TADS 3 freeware licence (`t3make/LICENSE.TXT`): free to copy with
the licence, never for a fee or with anything sold, and not to be changed
except to port it. So none of `tads/` goes into it, no source of it is kept
here, and no upstream file is edited. Windows's side of the port is
`t3make-port/`, under the same licence as the rest of it:

- `frob_config.h`: what FrobTADS's CMake would have written.
- `posix.h`, forced into every file: the POSIX calls Windows lacks.
- `osnetwin.h`: stand-ins for the networking layer, which is not built, so
  a game for the web interface will not compile.
- `oswinport.c`: the time zone, and whether a file is in a folder. FrobTADS
  looks for "/" alone, and so let no game write its `GameInfo.txt`.
