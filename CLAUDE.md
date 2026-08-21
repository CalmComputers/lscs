# Lightspeed

A Windows productivity suite for screen-reader users: a launcher shell
hosting a set of programs — file browsing, text editing, media playback,
reference lookup — in one window, under one focus model and one speech
stream.

It is built on SRUI (`c:\srui`), which provides the accessible widget
tree, focus, dialogs, shortcuts, speech, and audio. This repository is
almost entirely product code; the platform layer lives there.

# 1. Layout

- `c:\lscs\Lightspeed` — the entry point. Services, the program
  registry, one `MultiAppHost`.
- `c:\lscs\Core` — the shell, the program contract, commands and
  bindings, the palette, search, settings, file routing.
- `c:\lscs\Files` — the filesystem layer: the index and its
  subscriptions, `DirectoryPane`, the file dialogs, shell interop.
  A library, not a program.
- `c:\lscs\Home` — the launcher and task switcher. The shell root.
- `c:\lscs\Explorer` — the file browser. A thin wrapper over
  `DirectoryPane`.
- `c:\lscs\Editor` — the text editor.
- `c:\lscs\MediaPlayer` — audio playback, playlists, the FX rack.
- `c:\lscs\Wikipedia` — the reference reader ("Wick").
- `c:\lscs\Settings` — indexed folders, the indexing log, audio.
- `c:\lscs\Tests` — the whole suite, xUnit, headless.
- `c:\lscs\docs` — `indexing.md`, `media-player-spec.md`, and
  `fixlist.md`, the working list of known defects.

# 2. Build, Test, Publish

- `dotnet build Lightspeed.slnx`
- `dotnet test Lightspeed.slnx` — 266 tests, all headless, no window and
  no native binaries involved. Runs in about two seconds; there is no
  reason not to run it.
- `dotnet publish Lightspeed` — self-contained, ReadyToRun, win-x64,
  never trimmed. Needs no arguments; see the comment in
  `Lightspeed/Lightspeed.csproj` for why each property is set.

Debug output is framework-dependent and light. `SelfContained` is gated
to Release because it applies to build as well as publish.

# 3. SRUI

Consumed as a `ProjectReference` to `c:\srui`, not as a package, because
the two are co-developed and a project reference fails the build the
moment a change in SRUI breaks this one. `samples/HelloSrui` over there
is the package-consumption canary; Lightspeed does not need to be a
second one. Revisit when SRUI is published to nuget.org.

`Lightspeed/Lightspeed.csproj` copies four native DLLs out of
`c:\srui\native\out`. Under a package reference those copies would be
unnecessary — the packages carry their own natives — so that item group
deletes on the day the reference changes.

# 4. Programs Become Assemblies

The plan, not the present state.

## 4.1 The target

Home is the only program inside the executable. Explorer, Editor,
MediaPlayer, Wikipedia, and Settings each become an assembly discovered
from a `programs/` folder at startup, so one can be replaced without
rebuilding the others. This is why Native AOT was dropped: an AOT image
has no JIT and cannot load a managed assembly at run time.

Home stays internal because it is the one program that is structurally
special — it is the shell root, never listed and never closable — and
because it is the recovery position. **The shell must start, reach Home,
and be usable with an empty or damaged `programs/` folder.** Home's
search hub still reaches recent paths and the filesystem, so a user in
that state can still find and open files through the OS.

## 4.2 What stays host-side

`Lightspeed.Core`, `Lightspeed.Files`, `Srui`, and `Srui.Audio` load
with the executable and are shared. A program assembly must never carry
a private copy of any of them: two copies of `Lightspeed.Core` means two
`ProgramDefinition` types, and the shell will not accept the one it did
not define. Mechanically that means `Private=false` on the project
references and the default load context, not a collectible one — the
goal is replace-and-restart, not hot reload.

Programs may carry their own private dependencies in `programs/`.
Nothing in `Lightspeed.deps.json` will describe them, so the loader
resolves those itself.

## 4.3 The contract

An assembly-level attribute naming an entry type, so the loader does not
scan every type in every assembly. The entry type returns
`IEnumerable<ProgramDefinition>` given a services object carrying what
the current factories take between them: `FileIndexService`,
`IndexSubscriptions`, `IndexLog`, and `SettingsService`.

Home goes through the same interface as the external programs. One path,
or the path only external programs take will rot.

Programs are all first-party, so `Lightspeed.Core` does not need a
carefully evolved binary contract — everything is rebuilt together when
it changes. It does need a cheap version stamp checked at load, because
the whole point of the feature is that a user can end up with one stale
assembly beside five current ones.

## 4.4 Nothing may take the shell down

Today `Core/Shell.cs` throws `ArgumentException` from its constructor on
a duplicate or reserved settings key. That is right for compiled-in
programs and wrong for loaded ones: a stale assembly would kill the
window before it drew. Every per-program failure — a bad version stamp,
a settings-key collision, a factory that throws, an assembly that will
not load — becomes a refusal of that one program, announced, with the
shell carrying on. This is the same rule the router already states: a
bad handler must never take the shell down.

Related and already on the fixlist: §1.6, program factories running
without containment in `Spawn`.

## 4.5 Known blockers

**The audio settings document.** `Lightspeed/Program.cs:39-41` reads
`SettingsProgram.AudioSettingsKey` and `AudioJsonContext` before the
shell exists, to size the shared audio device at startup. The host
cannot reference an external assembly, and certainly not before the
loader has run. Move `AudioSettings`, its key, and its JSON context into
`Lightspeed.Core`: the buffer size configures the shared device, which
is a shell concern, and Settings-the-program merely edits it. This also
removes an existing oddity — Settings currently declares `"audio"` as
its own `SettingsKey`, naming its whole document after one of its three
sections.

**Program names are wire format.** Binding owners, learned keys, routing
overrides, and Go Here identities all persist the program's name, so a
rename orphans user state. Fixlist §5. First-party-only removes the
collision hazard but not this one.

**The loader needs a test.** `Tests` references the program projects
directly, which is fine and should stay — but at least one test must
drive the real discovery path, or the one genuinely new mechanism is the
one nothing covers.

## 4.6 Order

1. Move the audio settings document into `Lightspeed.Core` (4.5).
2. Per-program failure containment (4.4), while everything is still
   compiled in and the behaviour is easy to test.
3. The services object and the entry-point interface (4.3); move Home
   onto it with no loader yet.
4. The loader, the version stamp, and `programs/`. Wikipedia first — it
   is the most self-contained program and takes no index.
5. The rest, one at a time. MediaPlayer last; it is the largest and the
   only one pulling `Srui.Audio`.

## 4.7 Not the plan

Out-of-process programs over IPC were considered and set aside. SRUI is
a retained tree with one host, one focus, and one speech stream, so an
out-of-process program cannot own widgets; the honest versions are
either a remote widget protocol, which puts a round-trip in front of
every arrow key when speech latency is the product, or separate windows,
which gives up the unified palette and task switching that are most of
what the shell is. Where another language earns its place, the shape is
a first-party C# program with a worker subprocess behind it — that needs
no contract and can be added to any one program at any time.

# 5. Conventions

- Speech follows `~/.claude/CLAUDE.md` section 2. Terse; never repeat
  what was just spoken.
- Tests assert what a reader hears, through the recording harness in
  `Tests/ShellHarness.cs`. `ShellTestUi` for shell-level behaviour,
  `AppTestUi` for a single app.
- Settings documents are source-generated JSON. Keep it that way; the
  generators are faster than the reflection serializer and mean the
  loader will never need reflection-based serialization either.
- `docs/fixlist.md` is a working document. Items are deleted when fixed
  — the commit message is the record.
