# MyProgram

A Lightspeed program: PROGRAM_DESCRIPTION. It ships as a signed
assembly the Lightspeed shell loads at startup, reloads when a new
version is installed, and refuses if it does not verify. Lightspeed's
own project guide (`LIGHTSPEED_ROOTCLAUDE.md`, section 4) is the
contract; this file covers what is specific to this repository.

# 1. Layout

- `MyProgram\` — the program: `Lightspeed.MyProgram.csproj` and
  `MyProgramProgram.cs`, which holds the entry point (what the loader
  builds), the definition (what the launcher lists), and the instance
  (what one open window is).
- `MyProgram.Tests\` — xUnit, headless, through Lightspeed's harness.
- `MyProgram.slnx` — both.

Lightspeed is a sibling checkout, reached through the `LightspeedRoot`
property in both project files (`LIGHTSPEED_ROOT` from this folder's
subdirectories). `Lightspeed.Core` is a project reference with
`Private=false`: it is the shell's, shared with every program, and
never copied beside this one. The same goes for `Lightspeed.Files`,
`Srui`, and `Srui.Audio`.

# 2. Build, Test, Publish

- `dotnet build` — builds the program and, because
  `Lightspeed.Core` is a project reference, whatever of Lightspeed it
  needs. A Debug build also copies the program into Lightspeed's
  `programs-dev\`, which a Debug Lightspeed shell scans ahead of the
  user's installed programs: build here, then run Lightspeed, and the
  program is there.
- `dotnet test` — the whole suite, headless, in about a second.
- `dotnet publish MyProgram` — packs a signed
  `LIGHTSPEED_ROOTartifacts\myprogram-<version>.lsi`. Packing needs
  the machine's signing key (Lightspeed's `Tools\Pack keygen`, once);
  without it the publish fails rather than producing a package a
  shell would refuse.

Bump `Version` in `Lightspeed.MyProgram.csproj` for a release; the key
(`myprogram`) never changes.

# 3. Conventions

- Speech follows the rules in `~/.claude/CLAUDE.md`, section 2. Terse;
  never repeat what was just spoken.
- Tests assert what a reader hears: `ShellTestUi` spawns the program
  under a headless shell, `Spoken()` returns the utterances since the
  last call, `Input()` pushes a key.
- A program-defined type never leaves the instance that made it. The
  launch argument, search results, and the resume token are strings;
  the settings document crosses a reload as JSON. Lightspeed's guide,
  section 4.7, says why.
- The instance may hold the shell and its services directly. It never
  pushes a delegate of its own into them — no subscribing to shell
  events. Shell-owned state it watches is a version counter or a drain
  queue, read from the instance's own ticker.
