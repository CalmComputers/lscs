# Lightspeed Port Plan

This is the working design and roadmap for building Lightspeed in C# on SRUI. It is a planning document: as pieces land, their descriptions move into a real architecture document and are pruned from here. The Rust codebase at c:\lightspeed is a behavior reference only — Lightspeed C# is a new project with no compatibility obligations toward it, its config format, or its exact announcement wording. What carries over is the ideas: the launcher's learned, frecency-ranked search; the provider-merged result model; the live whole-volume file index; the merged-timeline media player; and the screen-reader-first announcement discipline throughout.

# 1. What SRUI Provides

The toolkit (c:\srui, consumed by ProjectReference) already covers everything the Rust version built by hand at the platform layer: the accessible widget tree, focus and navigation, dialogs and layers, shortcuts and key binding with reservation queries, speech through Prism, clipboard, and game audio. Most importantly, MultiAppHost (srui docs/architecture.md, section 10) is the task model: one window, one shared reader and sound manager, hosted apps with ctrl+tab MRU switching, graded switch announcements, background apps that keep running silently with opt-in announcements, drain-time inter-app messaging, and a close protocol. Lightspeed programs are hosted apps; Home is the launcher app fronting the rest, rebuilt from MultiAppHost.Apps on AppsChanged.

Programs are written natively in the retained SRUI idiom (the SruiTasks pattern): an application shell class, composite panels as Group subclasses, behavior by overriding On* methods, dialogs as layers. Nothing immediate-mode survives the port.

# 2. Project Layout

All projects target net10.0, nullable enabled, implicit usings, namespace root `Lightspeed`.

- Lightspeed.Core — the service layer: settings store, recency/frecency/learned-search state, file-open routing, the program registry and contract, the search engine and SearchSession. References Srui.Net (headless-friendly; no windowing assumptions).
- Lightspeed.Files — file index, the directory-pane component, shared file dialogs (Open, Save, Rename, New Folder, Delete Confirm), the in-folder search overlay, and shell interop (launching files, Open With enumeration and dialog, recycle-bin deletes). References Core.
- Lightspeed.Home, Lightspeed.Explorer, Lightspeed.Editor, Lightspeed.MediaPlayer, Lightspeed.Wikipedia — one project per program; programs never reference each other, only Core and Files (MediaPlayer additionally Srui.Audio; Wikipedia only Core — it reads the MediaWiki APIs over HTTPS and contributes streaming search).
- Lightspeed — the executable: MultiAppHost, program registration, host-level key bindings, native DLL staging from c:\srui\native\out.
- Lightspeed.Tests — xUnit, fully headless in the SRUI style: drive logical input into headless apps, assert what a recording reader hears.

# 3. Settings

One JSON file per program (plus a few shared stores such as recency) under %APPDATA%\Lightspeed, via source-generated System.Text.Json so Native AOT needs no reflection. Each program defines a plain settings class and a JsonSerializerContext. Two layers: the store (raw per-name Load/Save) and one process-wide service caching each named document, so every consumer holds the same object. Persistence is write-behind — code only mutates the shared document (collections included), and the shell flushes changed documents (detected by serialized-form comparison) once a second, on window focus loss, and at exit. Settings warnings (corrupt files, failed writes) are announced through the active app.

The store is deliberately paranoid, because settings are the one place data loss is unrecoverable:

- Saves serialize fully in memory first; only a successful serialization touches disk.
- Writes go to a temp file in the same directory, then move atomically over the target.
- A file that exists but fails to parse is preserved as a `.corrupt` sidecar before defaults are returned, so nothing is silently destroyed by a save that follows a bad load.

# 4. Core Services

- Recency and learned search: a recent-paths list, a frecency map (integer day-granular decay), and a learned query-to-item store that lets an exact repeated query surface what the user picked last time. Capacities and decay are constants tuned later; the structure is what matters.
- File routing: one entry point that resolves how to open a path — per-extension user override, then program registry by extension, then the executable-extension rule (run it), then the Open With chooser. The chooser lists internal programs, recommended external handlers from the Windows shell, and the system Open With dialog as fallback, with an "always use for this extension" checkbox that writes the override.
- Search engine: providers (learned, programs, recent, frequent, filesystem, plus program-contributed ones such as saved playlists) gather items for a query, each pre-scored and carrying its actions as data. Synchronous providers run on the app thread; the filesystem provider streams generation-tagged batches from a worker (Channel&lt;T&gt;), stale generations dropped at the pool boundary, cancellation on every query change. The pool dedupes by item identity with provider precedence and only ever sorts on the app thread. SearchSession wraps query state, the pool, live streams, and the cursor-diff announcements that keep speech tracking incoming batches without yanking the cursor.

# 5. Program Contract

A program registers a ProgramDefinition: its name, launcher visibility, lifecycle flags (closable, single-instance), a declared settings-store key (validated unique and non-reserved at shell construction; accessed through the context's Settings/SaveSettings), a factory that builds its widget tree into a freshly hosted app, and a list of capabilities — declarative "I can do x" records the rest of the system queries. Opening files with given extensions and opening folders carry an integer priority (highest claimant wins, registration order breaking ties); contributed search providers slot into the SearchPrecedence ladder (learned 100, programs 80, contributed 60 by default, recents 40 — provider order is dedup precedence). Handling media and answering global commands arrive as new derived records without touching the contract. The Shell owns the registry, the running instances, and the shared services (settings, recency, router, OS opener); programs reach all of it through the ProgramContext their factory receives. Spawning a single-instance program that is already running activates it and delivers the launch argument to its mailbox; a new instance gets the argument in its context.

# 6. Commands and the Palette

Commands are declared with an owner, and the owner decides visibility everywhere the command can appear (the palette, bind dialogs, shortcut dispatch). A command owned by a widget exists while that widget is reachable in its app's current layer: the editor's find and save are ontologically part of its edit box, so a file dialog layered over the editor hides them along with the widget. A command owned by the app exists while the app runs: the media player's transport is part of the app, not of any widget, so it stays visible and invokable inside that same dialog — the file dialogs carry their own browser command set without overshadowing the app level beneath them. App commands may additionally be global: invokable from other apps through the palette (most-recently-active order, labeled with their source) or a bound shortcut, executed in the owning app without switching to it. The palette is a set of filter lists over this pool — All Commands first, then one list per category in the shared category order. Binding is identity-keyed (scope, owner namespace, name) and multibind: capturing a combo adds it beside the existing ones, capturing a bound combo removes it, a same-app conflict moves the combo after confirmation, and a conflict with another app's global can coexist after one. The owner namespace is a widget family for widget commands — every directory pane binds as "Files", so a rebind follows the widget across hosts — and the program name for app commands. The shell also owns one global "Go Here" command per registered program: the palette lists one entry per other running task (activation switches to that exact instance), while a bound combo jumps to the program's most recent instance from anywhere, spawning one when none runs.

# 7. File Index

A background service owning an in-RAM name index per volume: initial parallel enumeration, then FileSystemWatcher incremental maintenance, with periodic re-walk as fallback when watching fails. It answers substring/fuzzy search, path existence, and directory listing for the browser, and takes synchronous write-through from file operations so the UI never waits on the watcher. Deletions tombstone rather than restructure, compacted by occasional rebuild. Nothing is persisted; the index rebuilds each launch and announces readiness through speech.

# 8. Programs

- Home: the shell root (never closable). A search field over the merged provider pool, a programs list, and a tasks list for switching. Activating a result dispatches its action, teaches the query-to-item association, and clears the search.
- Explorer: the directory pane plus the shared browser command set (marks, clipboard file ops, rename, new folder, delete, sort, in-folder search), persisted last folder.
- Editor: an EditBox-backed text editor with find (persistent query, wrap-around, spoken match context), the shared Open/Save dialogs, and an unsaved-changes close blocker.
- Media Player: playlists from files, folders, M3U, and chaptered M4B; one merged timeline across entries with seek steps from seconds to files; resume positions per playlist and per file with a duration threshold; saved playlists surfaced to Home's search; per-playlist FX chains with named presets; and — new relative to the Rust version — playback rate for audiobooks, since Srui.Audio already has the mechanism.

# 9. Audio Work in SRUI

Media playback needs land in Srui.Audio (in the srui repository), not here, so any SRUI consumer gets them: streaming playback for long files, decoding beyond cosmos's wav/flac/mp3/vorbis/opus (AAC, M4A/M4B, ALAC) via Windows Media Foundation bridged in as a data source, a device-free duration probe for playlist metadata, and M4B chapter extraction (Nero and QuickTime text-track forms) as pure managed parsing. Media Foundation under Native AOT (ComWrappers) is verified early; if it proves intractable, the fallback is native decoders in cosmos.

# 10. Conventions

- Deletes go through the recycle bin (IFileOperation); permanent delete is an explicit, separately-confirmed variant.
- The 10 KiB utterance cap (long text becomes "N characters") and silence-on-keydown responsiveness behavior are kept if Prism/SRUI does not already provide them — verify before reimplementing.
- Native AOT is a supported target from the start; every dependency choice is checked against it.
- Docs are prose with numbered headings and no history; commits are small and frequent.

# 11. Roadmap

1. Scaffolding, settings store, recency and routing services — headless, test-first.
2. The shell: host executable on MultiAppHost, Home skeleton, program registry, task switching.
3. File index, search engine, and Home's full search hub with learning.
4. Directory pane, file dialogs, shell interop, Explorer.
5. Editor.
6. Srui.Audio: streaming, Media Foundation decode, duration probe, chapters (parallel-capable with 2–5).
7. Media Player.
