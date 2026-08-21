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
- `c:\lscs\Core` — the shell and its services: the program contract,
  commands and bindings, the palette, search, settings, file routing,
  and the index with its subscriptions and log.
- `c:\lscs\Files` — the filesystem UI above the shell: `DirectoryPane`,
  the file dialogs, Open With, the clipboard, shell interop, and the
  filesystem search provider. A library, not a program.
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
- `dotnet test Lightspeed.slnx` — the whole suite, headless, no window
  and no native binaries involved. Runs in about two seconds; there is
  no reason not to run it.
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
second one. Revisit when SRUI is published to nuget.org, or never, since
SRUI and Lightspeed are effectively coded in lockstep.

`Lightspeed/Lightspeed.csproj` copies four native DLLs out of
`c:\srui\native\out`. Under a package reference those copies would be
unnecessary — the packages carry their own natives — so that item group
deletes on the day the reference changes.

# 4. Programs Become Assemblies

The plan, not the present state.

## 4.1 The target

Home and Settings stay inside the executable. Explorer, Editor,
MediaPlayer, and Wikipedia each become an assembly installed into a
folder under the user's local application data and loaded at startup, so
one can be replaced without rebuilding the others. This is why Native
AOT was dropped: an AOT image has no JIT and cannot load a managed
assembly at run time.

The line is not "these two are special" but: **is this the shell's own
contract with the user, or a program that happens to ship with
Lightspeed?** Launching and switching (Home) and configuring (Settings)
are the first. Everything else is the second. The rule decides program
fifty without being re-argued.

Both internal programs are also the recovery position. **The shell must
start, reach Home, and be usable with an empty or damaged programs
folder**, and Settings must be able to say why a program is missing —
see 4.5. Home's search hub still reaches recent paths and the filesystem
in that state, so a user there can still find and open files.

## 4.2 What stays host-side

`Lightspeed.Core`, `Lightspeed.Files`, `Srui`, and `Srui.Audio` load
with the executable and are shared. A program assembly must never carry
a private copy of any of them: two copies of `Lightspeed.Core` means two
`ProgramDefinition` types, and the shell will not accept the one it did
not define. Mechanically, `Private=false` on the project references.

Programs may carry their own private dependencies. Nothing in
`Lightspeed.deps.json` describes them, so the loader resolves those
itself.

## 4.3 The contract

`[assembly: ProgramAssembly(typeof(SomeEntry))]` names an
`IProgramEntry`, so the loader reads one attribute rather than scanning
every type. The entry returns `IEnumerable<ProgramDefinition>` given a
`ProgramServices` carrying what the shell owns and keeps for the
process: `FileIndexService`, `IndexSubscriptions`, `IndexLog`, and
`SettingsService`. The entry type needs a parameterless constructor,
because the loader builds it.

The attribute also carries `ContractVersion`, defaulting to the constant
the assembly compiled against — the answer that stays correct without
being maintained.

Home and Settings go through the same interface. One path, or the path
only external programs take will rot.

The services object carries what the shell owns and any program may ask
for. A dependency one program owns — Wikipedia's `IWikiApi`, and
whatever the next program invents — stays in that program's own factory
and never appears here; a shell-wide type with a slot per program is the
shape to avoid. Tests reach factories directly rather than through
discovery, which is also why the loader needs a test of its own (4.8):
it keeps a program's tests independent of whether that program is
currently internal or external, so converting one churns no tests.

Programs are all first-party, so `Lightspeed.Core` does not need a
carefully evolved binary contract — everything is rebuilt together when
it changes. It does need a cheap version stamp checked at load, because
the whole point of the feature is that a user can end up with one stale
assembly beside five current ones.

## 4.4 Declared settings

Settings is a unified, searchable screen over every installed program's
configuration, including programs that are not running. A program
declares its settings as a list of descriptors — name, description,
keywords, and a typed getter and setter pair — not as a schema:

    new SettingDescriptor.Int("Buffer size", "Frames per audio callback.",
        get: () => s.PeriodFrames, set: v => s.PeriodFrames = v,
        min: 64, max: 4096)

Descriptors keep the typed settings class and its source-generated JSON
context intact, and require no reflection, which a schema-driven UI
editing fields by name would. Reading and writing user data stays
reflection-free: no `GetType()` on a settings document, no serializer
that discovers properties at run time. Discovery is the one place
reflection is correct — the loader reads an assembly attribute and
constructs one entry type per assembly — and it is bounded to that,
touching no user data.

The declaration hangs off the definition, not the instance —
`Capability.DeclaresSettings(Func<Shell, IReadOnlyList<SettingDescriptor>>)`,
so the program pulls its own typed document and returns descriptors
bound to it with no UI and no running instance. The factory takes the
shell rather than just the settings service because applying a setting
may reach shell state — the buffer-size setter resizes the shared
device through the host.

The kinds are a closed set, switched over exhaustively by the renderer:
`Toggle` (flips in place, no dialog), `Choice` (options produced at
editor open, so labels may depend on live state the listing must not
touch), `WholeNumber` (a slider), `Text`, and `PathList` — the shape of
settings that are memberships with consequences rather than values,
which is what the indexed-folder list is; its add and remove return
outcomes to speak, and an optional poll runs while its editor is open.
Setters return an announcement beyond the widget's echo, or null.
Search matches name, keywords, and description, name outranking the
hidden fields. Value-bearing kinds render their current value in the
line, read live. Pages that are not settings (the indexing log) ride
along as plain items the renderer adds locally.

Keybindings stay out. The palette's bind dialog is contextual and better
than a list; Settings may display bindings but does not own them.

## 4.5 Nothing may take the shell down

Today `Core/Shell.cs` throws `ArgumentException` from its constructor on
a duplicate or reserved settings key. That is right for compiled-in
programs and wrong for loaded ones: a stale assembly would kill the
window before it drew. Every per-program failure — a bad version stamp,
a settings-key collision, a factory that throws, an assembly that will
not load — becomes a refusal of that one program, announced, with the
shell carrying on. This is the rule the router already states: a bad
handler must never take the shell down.

An announcement is heard once. The refusals also need somewhere to be
read later, so a startup that refused anything opens a dialog listing
what did not load and why — an info box to begin with, growing the
actions a refused program needs (uninstall, roll back to the previous
version) as the installer arrives. That is the second reason Settings is
internal: its Programs section is where the same list is read on demand
rather than at launch.

The dialog lands with the loader at step 7, which is the first thing
that can refuse a program. Until then the machinery underneath it is
built and in use: `Shell.Announce` holds anything raised before an app
exists to speak it, and `SettingsService` replays warnings raised before
anyone subscribed, so a corrupt document at launch is heard rather than
lost. A failed spawn already unregisters, announces, and returns null
rather than unwinding through the input path.

## 4.6 Packaging and installation

A program is distributed as an `.lsi` file: a zip with a JSON manifest
at the root, carrying a stable key, a version, a description, the
dependency list, and any assets. Zip because `System.IO.Compression` is
in the BCL and nupkg, vsix, crx, and jar are all this; there is no
container worth inventing.

Three places metadata lives, and they do not overlap:

- **The assembly attribute** stamps what the code needs to run —
  contract version, entry type. Inseparable from the code, and read
  without committing to a load via `MetadataLoadContext`, which opens an
  assembly for inspection only and never executes it.
- **The package manifest** stamps what the installer needs to install.
  Read without extracting or loading anything.
- **The installed-state record**, written by the installer and read by
  the shell at startup. The `.lsi` is never opened at launch.

Installation extracts to
`%LOCALAPPDATA%\Lightspeed\programs\<key>\<version>\`. The version in
the path is load-bearing, not tidiness: **a loaded assembly's file is
locked on Windows and cannot be overwritten**, so an in-place updater
would be fighting the lock. Versioned directories mean the new version
loads from a path nobody holds, the old file stays locked and unused,
and stale versions are swept at next launch when nothing is loaded.
Rollback and side-by-side come free with it.

The stable key is also the identity fixlist item 5 wants. Binding
owners, learned keys, routing overrides, and Go Here all persist the
display name today, so a rename orphans user state; once programs
arrive with a key, that is what they key on, and display names become
free to change.

Every program is loaded at launch, because settings descriptors need
live delegates and the router needs capabilities before it can answer.
If fifty programs ever make startup sag, the escape hatch is that
capabilities are static data and could be cached in the installed-state
record with the assembly loaded lazily — so do not design that record in
a way that forecloses it. Do not build it before measuring.

## 4.7 Reload

The goal: a program is updated, its instance restarts, and it comes back
with its state. Reaching it has two halves, and only one of them is
hard in the way it first appears.

**Teardown is the half that matters.** Closing the instance,
unsubscribing every event, evicting its settings document, releasing its
audio objects, dropping its definition. It is entirely within our
control, it must be exact, and it is worth doing regardless of reload
because it is also what makes an ordinary program close clean.

**Unloading the assembly is best-effort.** `AssemblyLoadContext.Unload`
is a request, not a command: the context dies only when every reference
into it is gone, and when one is missed there is no exception, only a
leak found with a memory dump. Treat collection as an optimisation and
never assert on it. A leaked generation is a few megabytes of metadata,
which nobody notices. The hazard people fear here is memory, and memory
is the part that does not matter — what matters is two live versions of
a program running at once, and that is prevented by the teardown, not by
the unload.

**The factory holds nothing; the instance holds whatever it likes.** An
instance is created, lives, and dies, and everything it referenced is
garbage the moment it is torn down — so it may reference the shell and
its services directly, and should, rather than reaching through handles
and identifiers to satisfy a constraint that does not apply to it. The
factory is what the shell holds for the process's whole life, so it is
the factory whose references pin an assembly.

That is not an argument for splitting `ProgramDefinition` into data plus
a delegate source. A shell able to spawn any program at any moment must
hold something that can produce its `Build`, and that something lives in
the assembly, so the assembly is pinned during normal operation either
way; what unpins it is dropping the registration, which teardown does
already. The split's real payoff is listing a program without loading
it, which is the lazy-loading escape hatch in 4.6 — deferred until
startup is measured, and not to be foreclosed.

The subtlety worth stating plainly: a program reading shell state is
free, but a program *subscribing* to shell state is not. `Warning +=`
reads in the source as a reference from the program to the shell, and is
a reference from the shell to the program at run time. Therefore
subscriptions are best avoided in factory code — prefer tick-style
methods, or requests for static methods that run outside the context of
an instance, such as notifications and search providers.

The exception is a subscription to something that outlives the instance:
the host, the index, `IndexSubscriptions`. Unhook it on a definite
close. `Settings`' indexed-folders dialog is the pattern — subscribe,
and drop it in `dialog.Closed` — and `context.Hosted.Closed` is the
instance-level hook. Tickers need no such care: `App.StartTicker` is
app-owned, so a ticker and its handlers die with the app.

Audio is not the special case it looks like. `SoundEffect` in
`Srui.Audio` is a pure data record hierarchy with no delegates, so an FX
chain is fully describable as data. Effect chains, buses, and the device
belong to a shell-owned audio service that programs call into; native
callbacks then run against shell code, never against an assembly being
torn down, and a restarting instance re-acquires the same objects from
the service instead of rebuilding them. This is wanted independently —
FX chains are not going to stay MediaPlayer-exclusive. The one rule that
keeps it true: a program must never hand the audio service a delegate to
run, or program code is back on the audio thread. Custom effects are not
a good idea in managed code anyway — the GC and the absence of realtime
guarantees, not raw speed — so this is a footgun we are unlikely to hit
by accident.

Most of the goal needs no unload at all. "The player restarts with its
playlist and FX" is instance restart plus session restore, and
MediaPlayer already persists playlists, positions, and FX chains. Build
that first; it is crash recovery on its own merits. Genuine reload adds
only that the new assembly takes effect without a process restart.

## 4.8 Known blockers

**The audio settings document.** `Lightspeed/Program.cs` reads
`SettingsProgram.AudioSettingsKey` and `AudioJsonContext` before the
shell exists, to size the shared device at startup. No longer fatal now
that Settings is internal, but `AudioSettings`, its key, and its context
still belong in `Lightspeed.Core`: the buffer size configures the shared
device, which is shell state that Settings merely edits. It also ends
Settings declaring `"audio"` as the name of its whole document when it
is one of three sections.

**`SettingsService` pins program types.** `Entry` holds `object
Document` — a live instance of a program-defined settings class — and
`JsonTypeInfo Type`, which points into that program's static
source-generated context. Both are shell-owned references into the
assembly, and both must be evicted on teardown.

**The loader needs a test.** `Tests` references the program projects
directly, which is fine and should stay — but at least one test must
drive the real discovery path, or the one genuinely new mechanism is the
one nothing covers.

## 4.9 Order

1. Done. Move the audio settings document into `Lightspeed.Core` (4.8).
2. Done. Per-program failure containment (4.5), while everything is
   still compiled in and the behaviour is easy to test.
3. Done. The services object and the entry-point interface (4.3) —
   every program moved onto it, not just Home and Settings, so step 9
   is purely moving assemblies.
4. Done. Settings descriptors and the unified screen (4.4), still with
   everything compiled in.
5. The shell-owned audio service (4.7), which MediaPlayer moves onto.
6. Per-instance subscription scopes and exact teardown (4.7).
7. The loader, the version stamp, and the installed-state record.
   Wikipedia first — the most self-contained program, and it takes no
   index.
8. The `.lsi` format and the installer (4.6).
9. The rest, one at a time. MediaPlayer first; it is the largest, so it
   catches contract problems while only one program has been converted.
10. Reload on top, once the boundary is already reference-clean.

There is no external user yet, so the installer and the update flow can
stay crude for a long while; the mechanism is what is being built, not
the polish.

## 4.10 Not the plan

Out-of-process programs over IPC were considered and set aside. SRUI is
a retained tree with one host, one focus, and one speech stream, so an
out-of-process program cannot own widgets; the honest versions are
either a remote widget protocol, which is dangerous because it invites
desync and disqualified because it puts a round-trip in front of every
arrow key when speech latency is the product, or separate windows, which
give up the unified palette and task switching that are most of what the
shell is.

WASM was considered on the same ground. Its boundary is in-process and
cheap enough that a remote widget protocol would actually be viable on
latency, unlike naive IPC — but it would mean every program written
against a foreign ABI instead of against SRUI, which buys sandboxing of
untrusted code when every program is first-party.

Where another language earns its place, the shape is a first-party C#
program with a worker subprocess behind it. That needs no contract and
can be added to any one program at any time.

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
