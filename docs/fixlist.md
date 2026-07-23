# Lightspeed Fixlist

A working document: items are removed entirely when fixed (the commit message is the record). Line numbers are as of 2026-07-23 and will drift; the file and member names are the stable anchors. Findings come from a full architectural review of the codebase; nothing here is speculative — every item was verified in source.

# 1. Correctness and Data Integrity

## 1.1 Disk enumeration under the index write lock

`ApplyCreate` calls `AddPath`, which calls `IndexNewSubtree`, which recursively enumerates the created subtree from disk while holding the forest's global write lock (Files/FileIndexService.cs:515-527 and 1300-1336). `ApplyRename` does the same for cross-directory moves via `RemoveSubtree` plus `AddPath` (554-559). A watcher event for a large folder moved into an indexed root — or a UI-thread write-through from a paste (Files/DirectoryPane.cs:318, 323) — blocks every reader, including the UI thread's `ListChildren` and `Lookup`, for the whole enumeration. `ShallowFill` already does it right (enumerate outside, lock to splice, 905-919); apply the same shape here: enumerate the subtree into a detached node graph first, then take the write lock only to attach it. This is the worst concurrency defect in the codebase.

## 1.2 Playlist identity by dot-sniffing

`IsFilePathId` classifies any id containing a dot as a file path (MediaPlayer/MediaPlayerProgram.cs:662-663), so a playlist saved as "My.Favorites" is filed under file-position rules (duration thresholds, `FilePositions`) instead of playlist rules. Live bug, inherited verbatim from the Rust version. Replace with an explicit namespace — a `playlist:` prefix on saved-playlist ids, or a flag carried beside the id — and migrate existing saved positions on load (one pass: ids that match a saved playlist name move to the new form).

## 1.3 The .bat/.cmd routing collision

Editor claims `bat`, `cmd`, `ps1` (Editor/EditorProgram.cs:64-66); the router consults the program registry before the executable rule (Core/FileRouting.cs:138-146), and `Executables` lists bat and cmd as run-on-activation (81). Net effect: activating `install.bat` in Explorer opens it for editing rather than running it. Decide the intent. If scripts should edit by default (defensible — running a batch file on Enter is a footgun), remove bat/cmd from `Executables` and say so in the architecture doc; if they should run, drop the claims from Editor and rely on Open With for editing.

## 1.4 Symlink and junction recursion

`FileTransfer.CopyDirectory` (Files/FileClipboard.cs:67-78) and `AudioFiles.CollectAudioFiles` (MediaPlayer/PlaylistModel.cs:261-287) both recurse with no reparse-point guard; a directory-junction cycle hangs or overflows the stack. The index already guards exactly this (Files/FileIndexService.cs:867-871) — propagate the check to both walkers.

## 1.5 Settings warnings lost at startup and exit

`Shell` subscribes `Settings.Warning` at Core/Shell.cs:105, but the index settings read (Lightspeed/Program.cs:24) and audio settings read (39-41) run before the Shell exists, so a corrupt file at launch is preserved on disk but announced to no one. At the other end, the final `shell.SaveState()` (66) runs after the host closed, so a failed final write is silent and the changes are gone. Queue pre-shell warnings and announce them once the shell is up; run the final flush before the host tears down (or report failure through a message box as a last resort — silent loss is the one unacceptable outcome).

## 1.6 Spawn has no containment around program factories

`definition.Build(context)` at Core/Shell.cs:356 can throw with the instance already in `_instances` (340) and `_recentApps` (345), unwinding through the input path with half-registered state. Wrap it: on failure, unregister, announce ("ProgramName failed to start"), and keep the shell alive — matching the router's own "a bad handler must never take the shell down" rule (Core/FileRouting.cs:30).

## 1.7 Filesystem search caps before ranking

`FilesystemSearchProvider` scans at most `ScanCap = 5000` index hits in node order and ranks only those (Files/FilesystemSearchProvider.cs:13-14, 34-48; the index stops the sweep at the cap, Files/FileIndexService.cs:346). For a common substring on a large index, the globally best match may never be scored — the Rust version ranks the full hit set and is the behavior reference here. Fix without giving up responsiveness: rank while scanning into a bounded max-heap (keep the top 500 by score, never materialize the rest), or two-pass with the cap applied after scoring.

# 2. Responsiveness (App-Thread Disk Work)

For this product a frozen UI is total silence, so these rank just below correctness. All four should end up on the same pattern the codebase already uses well: background work, ticker-polled completion, progress announced through speech, cancel available.

## 2.1 Paste and permanent delete

Paste copies whole trees synchronously on the app thread (Files/DirectoryPane.cs:293-344); permanent delete recurses likewise (357-377). Move to a worker with spoken progress ("Copying, 40 of 120 files") and Escape-to-cancel; on completion, write through to the index as today.

## 2.2 Sort by size and date stats the disk per comparison

The comparers construct `FileInfo` per comparison (Files/DirectoryPane.cs:534-583) — O(n log n) disk hits per sort. Snapshot the metadata once into the entry list, then sort in memory.

## 2.3 Media player folder loads probe every file

`load folder` runs a recursive scan plus a synchronous duration probe per file (MediaPlayer/MediaPlayerProgram.cs:250-257, 292-304). A thousand-file folder freezes the app for the whole pass. Stream results from a worker: entries appear with durations back-filled as probes complete, matching how index search already streams.

# 3. Settings Flush Scalability

`Flush` serializes every cached document each second to compare serialized forms (Core/SettingsStore.cs:214-239), and `SaveState` additionally rebuilds recency, learned, and routing snapshots per pass (Core/Shell.cs:431-437). `MediaPlayerSettings` holds all saved playlists, positions, and FX chains in one document (MediaPlayer/PlaylistModel.cs:17-29), so a user with a few large playlists pays megabytes of JSON serialization per second on the app thread, forever. Add dirty tracking — a version counter services bump on mutation, or at minimum a cheap hash gate before full serialization — so an idle app serializes nothing.

# 4. Index Concurrency Polish

These are real but bounded; none is user-visible today.

## 4.1 Walk workers busy-spin

The worker loop does `TryDequeue` else `Thread.Yield()` (Files/FileIndexService.cs:823-831); up to eight threads burn CPU for the duration of a slow enumeration on a network share. Use a blocking handoff (`BlockingCollection` or a semaphore).

## 4.2 Searches hold the read lock across the name-cache rebuild

The lazy cache rebuild is O(all names) and runs under the read lock along with the scan (277, 295-335); `ReaderWriterLockSlim` queues new readers behind waiting writers, so UI write-throughs can stall behind a big search. Rebuild the cache outside the lock, or move UI write-through off this lock entirely.

## 4.3 Guarded swallows exceptions silently

The empty catch at 1192-1203 is right to exist (a pool-thread escape kills the process) and wrong to be silent — `_log` is a field away. An index bug currently manifests as unexplained drift. Log it.

## 4.4 Dispose never joins the builder thread

573-588: a walk can still be splicing after disposal returns. Join with a timeout, or document why not.

## 4.5 Walk workers lack a top-level catch

823-884: safety rests on the `IOException or UnauthorizedAccessException` filter at 838 being exhaustive for `EnumerateFileSystemInfos`. One novel exception type is process death. Add the cheap insurance and route it through the (now logging) guard.

# 5. Identity and Migration Liabilities

Program names are wire format in four persistent stores: binding owners (Core/CommandBindings.cs:110-116), learned keys (Core/Search.cs:27), routing overrides (`SavedOpener.Program`), and Go Here identities (Core/Shell.cs:73-74, 118-130). Renaming a program silently orphans user bindings, learned picks, and overrides. A full stable-id scheme is probably overkill at this scale; the minimum is (a) a comment on `ProgramDefinition.Name` stating that renames break persisted state, and (b) a rename-migration pass pattern established once so the first real rename has a template. Related: `RefreshCommands` clears and rebuilds the entire app command set on every playlist mutation (MediaPlayer/MediaPlayerProgram.cs:920, 998-1001) — correct today because rebind overrides re-apply on `Add`, but it churns command object identity; any dialog caching a `Command` reference goes stale. Rebuild only the playlist-derived commands, or reuse instances.

# 6. Testability Seams

## 6.1 Wikipedia statics

`WikiHttpApi`'s rate-limit gate, cache, and cooldown are static (Wikipedia/WikiApi.cs:65-68, 110-113), which is why they have zero coverage. Make them instance state injected through `IWikiApi` construction.

## 6.2 MediaPlayer global test seams

`AudioFactoryForTest` and `ProbeForTest` are internal mutable statics (MediaPlayer/MediaPlayerProgram.cs:112-114), forcing `DisableParallelization` on the whole media suite (Tests/MediaPlayerTests.cs:11-12). Move them onto the definition or context so tests parallelize.

## 6.3 Extract the timeline from PlayerInstance

The merged-timeline math (`TotalDurationMs`, `SeekToGlobal`, MediaPlayer/MediaPlayerProgram.cs:532-629) and the position-persistence policy (665-719) are pure logic trapped in a 1600-line UI partial, currently testable only through the full harness. Extract a `Timeline` value type plus a small position-policy type; both the class and the 843-line test file shrink.

## 6.4 SearchSession.Dispose races its own retirement scheme

`Dispose` disposes the live CTS and all retired sources while worker streams may still hold their tokens (Core/SearchSession.cs:163-171) — exactly the hazard `RetireCancellation` exists to avoid (99-103). Low stakes, but internally contradictory: let disposal defer to the retirement bookkeeping. Also, the stacked duplicate summary blocks at 95-103 put `Poll`'s doc comment on `RetireCancellation`; fix while in there.

# 7. Small Cleanups

- `IsInside` is duplicated (Files/FileIndexService.cs:1212-1218 and Files/IndexSubscriptions.cs:139-145).
- Four near-identical "last folder, else special folder, else C:\" ladders (Editor/EditorProgram.cs:178-186, Explorer/ExplorerProgram.cs:55-63, MediaPlayer/MediaPlayerProgram.cs:874-880, Settings/SettingsProgram.cs:141-147) — one shared helper.
- `NullFileOpener` is dead and its comment stale (Core/FileRouting.cs:56-59).
- `CommandBindings` header says "persists immediately" (Core/CommandBindings.cs:14) but persistence rides the write-behind flush; fix the comment.

# 8. Documentation

- Write the real architecture doc that port-plan.md promised and never got: project layout, the program contract, the settings model, the index's threading rules, command identity. docs/indexing.md and docs/media-player-spec.md already exist as the pattern.
- Playback rate for audiobooks was planned as the one new-versus-Rust feature and does not exist in the code. It stops being a doc bug once port-plan.md is gone, but the feature itself is still wanted; it belongs on the roadmap, not forgotten.
