# Why Lightspeed Is Written in C#

Lightspeed began as a Rust codebase (c:\lightspeed, retained as a behavior reference). The rewrite was not a judgment on Rust as a language; it was a judgment on what this particular product spends its lines on. This note records the reasoning so it does not have to be re-litigated from memory.

# 1. The Platform Layer Was the Project

The Rust version hand-built everything beneath the programs: an immediate-mode accessible UI toolkit, the frame scheduler and task model, input mapping, key-combo handling, TTS integration, clipboard, and an audio engine with its own decoders and FFI bindings. That platform layer was roughly two-thirds of the codebase, and every hour spent on it was an hour not spent on the programs users actually touch. SRUI already provides the entire layer in C# — the accessible widget tree, focus, dialogs, shortcuts, speech, audio, and the multi-app host — so Lightspeed C# consists almost entirely of product code.

# 2. Windows Is the Substrate, and C# Speaks It Natively

Lightspeed is a Windows program for Windows screen-reader users, and its features lean hard on the OS: IFileOperation for recycle-bin deletes, shell Open With enumeration, Media Foundation for audio decoding, FileSystemWatcher for the live index. In C# these are first-class citizens — source-generated COM interop and LibraryImport work under Native AOT with no ceremony. In Rust the same integrations meant hand-maintained sys crates and the windows crate ecosystem, whose churn showed up concretely: the Rust lockfile carried four coexisting versions of the windows crate through no fault of the application code.

# 3. Nothing Structural Was Given Up

The properties that made the Rust version good survived the port: headless behavior testing (drive logical input, assert what a recording reader hears), atomic settings persistence, the provider-merged search model, and the announcement discipline throughout. Native AOT keeps deployment a single self-contained binary. What did not survive was accidental complexity — the port collapsed three scoring systems into one, replaced a god-object kernel with injected services, and traded per-frame command re-declaration for command ownership.

# 4. What Rust Still Does Better

Honesty requires the other column. The Rust implementation ranks filesystem search over the full hit set with SIMD scanning and scored fuzzy matching, where the C# side currently caps before ranking (see the fixlist); borrow checking made its single-threaded core provably free of shared mutable state; and cancellation tokens without disposal semantics are simply a nicer primitive than CancellationTokenSource retirement bookkeeping. These are real costs, accepted because they are local and fixable, while the platform-layer economics of section 1 are neither.
