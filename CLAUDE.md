# Lightspeed

A Windows productivity suite for screen-reader users: a launcher shell
hosting programs in one window, under one focus model and one speech
stream. Built on SRUI (`..\srui`, a project reference, co-developed).
GPL-3.0-only; no outside contributions.

`Core` is the shell and its services, `Files` the filesystem UI, `Home`
and `Settings` the built-in programs; every other `<Folder>\Lightspeed.<Folder>.csproj`
is a program, loaded from a signed `.lsi` package at run time. A
program with a doc of its own keeps it in `docs\` (`organizer.md`,
`intfic.md`).

`docs\architecture.md` is the full description, by section: 1 layout,
2 build and publish, 4 programs as assemblies (contract, packaging,
reload), 5 drives, 6 conventions, 7 notifications, 8 the window. Read
the section a task touches, not the whole thing. `docs\fixlist.md` is
the known defects.

## Build and test

- `dotnet build Lightspeed.slnx`; `dotnet test Lightspeed.slnx` runs
  the whole suite headless. It takes a while, so work on one program
  runs only that program's tests (`dotnet test Tests --filter
  "FullyQualifiedName~Organizer"`); a change across several programs,
  or to Core, Files, or SRUI, runs the whole suite.
- `SRUI_RECORD=1 dotnet test` re-records scenario files.
- A Debug build of a program packs and signs itself; a running Debug
  shell picks it up autoamtically. Needs the signing key (`dotnet run --project Tools/Pack -- keygen`). Viv has hers already so don't worry about it.

## Rules that break things quietly

- Changing or removing anything programs compile against (Core, Files,
  SRUI) bumps `CurrentContractVersion` in the same commit.
- A program never pushes a delegate or event handler into the shell,
  and a program-defined type never leaves its instance: strings and
  Core types only (4.7).
- Paths the user can type or pick go through `Drives`, never raw
  `System.IO` (5.2).
- Tests assert exactly what is spoken, with `Expect`; no substring
  matching.
- Speech is terse and never repeats; a dialog opened on purpose has no
  title. See section 6.
- Settings documents are source-generated JSON; no reflection on user
  data.
