# MyProgram

A Lightspeed program: PROGRAM_DESCRIPTION. It ships as a signed
assembly the Lightspeed shell loads at startup, reloads when a new
version is installed, and refuses if it does not verify. Lightspeed's
architecture guide (`docs/architecture.md` in the Lightspeed checkout,
section 4) is the contract; this file covers what is specific to this
repository.

It is GPL-3.0-only (`LICENSE`), as Lightspeed and every program it
loads are.

# 1. Layout

- `MyProgram\` - the program: `Lightspeed.MyProgram.csproj` and
  `MyProgramProgram.cs`, which holds the entry point (what the loader
  builds), the definition (what the launcher lists), and the instance
  (what one open window is).
- `MyProgram.Tests\` - xUnit, headless, through Lightspeed's harness;
  `scenarios\` holds recorded exchanges the tests replay.
- `MyProgram.slnx` - both.

Lightspeed is a separate checkout, found through the `LIGHTSPEED_ROOT`
environment variable - read live by `Directory.Build.props` on every
build, a folder `lscs` beside this repository when unset - and reached
from both project files as
`LightspeedRoot`. SRUI must sit beside it, as Lightspeed expects.
`Lightspeed.Core` is a project reference with
`Private=false`: it is the shell's, shared with every program, and
never copied beside this one. The same goes for `Lightspeed.Files`,
`Srui`, and `Srui.Audio`.

# 2. Build, Test, Publish

- `dotnet build` - builds the program and, because
  `Lightspeed.Core` is a project reference, whatever of Lightspeed it
  needs. A Debug build also packs and signs the program into
  Lightspeed's `artifacts\dev\`, which a Debug Lightspeed shell
  installs from at startup and while it runs: build here, and the
  program is there, in a shell already running too. Packing needs this
  machine's signing key (`Pack keygen` in Lightspeed's `Tools\Pack`).
- `dotnet test` - the whole suite, headless, in a few seconds.
  `SRUI_RECORD=1 dotnet test` re-records every scenario file a run
  touches, for re-approving an intentional speech change as a diff.
- `dotnet publish MyProgram` - packs a signed
  `artifacts\myprogram-<version>.lsi` in the Lightspeed checkout.
  Packing needs
  the machine's signing key (Lightspeed's `Tools\Pack keygen`, once);
  without it the publish fails rather than producing a package a
  shell would refuse.

Bump `Version` in `Lightspeed.MyProgram.csproj` for a release; the key
(`myprogram`) never changes.

# 3. Conventions

- Speech follows CalmComputers' private `guidelines\screen-reader.md`.
  Terse; never repeat what was just spoken.
- Tests assert what a reader hears, through SRUI's harness
  (`Srui.Testing`; SRUI's `docs/architecture.md`, section 12).
  `ShellTestUi` is a headless shell; `Spawn`, every `Press`, `Type`,
  `Tick`, and `Wait` is a step, and `Expect` asserts exactly what the
  last step spoke, in order - `ExpectNoSpeech` that it spoke nothing.
  Speech a test does not ask about is out of its scope. `Wait` moves
  the clock; `Until` is the one wait on real time, for work on another
  thread. A scenario file freezes a whole exchange.
- A program-defined type never leaves the instance that made it. The
  launch argument and search results are strings; the settings
  document crosses a reload as JSON. Lightspeed's
  `docs/architecture.md`, section 4.7, says why.
- The instance may hold the shell and its services directly. It never
  pushes a delegate of its own into them - no subscribing to shell
  events. Shell-owned state it watches is a version counter or a drain
  queue, read from the instance's own ticker.
