using Lightspeed.Core;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>
/// The index against the disk, whatever happened between. Each seed is
/// a run of random file operations; the events for them arrive late, in
/// order, a few at a time, as a busy watcher's do; some are also written
/// through at once, as a pane's are; folders are browsed and walks land
/// in the middle of it. When everything has been delivered the index
/// must say what the disk says. A failure names its seed and what was
/// done.
/// </summary>
public sealed class FileIndexConvergenceTests(ITestOutputHelper output)
{
    private sealed class Run : IDisposable
    {
        private readonly IndexSandbox _sandbox = new();
        private readonly Random _random;
        private readonly FileIndexService _index;
        private readonly Queue<Action> _events = new();
        private int _made;
        public List<string> Did { get; } = new();

        /// <summary>Not under Did's lock, which is held while the index is
        /// called: it logs from inside its own.</summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _logged = new();

        private readonly bool _watched;

        /// <param name="watched">With the real watcher, and none of the
        /// events made here.</param>
        public Run(int seed, bool watched)
        {
            _watched = watched;
            _random = new Random(seed);
            _sandbox.File("a/one.txt", "x");
            _sandbox.File("a/b/two.txt", "x");
            _sandbox.Folder("c");
            _index = new FileIndexService(new[] { _sandbox.Root }, _logged.Enqueue) { WatchesDisk = watched };
            // Changes made while a folder is walked, and events that
            // arrive then.
            var turns = 0;
            _index.SubtreeWalkedForTest = _ =>
            {
                lock (Did)
                {
                    if (Interlocked.Increment(ref turns) > 200) return;
                    Did.Add("  mid-walk:");
                    for (var i = _random.Next(3); i > 0; i--) Step();
                    Did.Add("  walked");
                }
            };
            _index.Start();
            Poll.Until(() => _index.IsReady, "the index to walk the root");
        }

        public void Dispose()
        {
            _index.Dispose();
            _sandbox.Dispose();
        }

        private string[] Folders() =>
            Directory.GetDirectories(_sandbox.Root, "*", SearchOption.AllDirectories).Prepend(_sandbox.Root).ToArray();

        private T Pick<T>(IReadOnlyList<T> from) => from[_random.Next(from.Count)];

        private string Short(string path) => Path.GetRelativePath(_sandbox.Root, path);

        /// <summary>A name in a folder: usually one of a few, so that
        /// names are used again.</summary>
        private string Name(string folder) =>
            Path.Combine(folder, _random.Next(4) == 0 ? $"n{_made++}" : Pick(new[] { "p", "q", "r" }));

        private void Say(string what)
        {
            lock (Did) Did.Add(what);
        }

        public void Step()
        {
            switch (_random.Next(10))
            {
                case 0 or 1 or 2: Deliver(_random.Next(1, 4)); break;
                case 3: Browse(); break;
                case 4 or 5: Make(); break;
                case 6: Remove(); break;
                default: Move(); break;
            }
        }

        public void Deliver(int count)
        {
            while (count-- > 0 && _events.TryDequeue(out var deliver)) deliver();
        }

        private void Browse()
        {
            var folder = Pick(Folders());
            Say($"browse {Short(folder)}");
            _index.ListChildren(folder);
        }

        private void Event(string what, Action deliver)
        {
            if (!_watched) _events.Enqueue(() => { Say($"  event {what}"); deliver(); });
        }

        private bool Through => _random.Next(3) == 0;

        private void Make()
        {
            var path = Name(Pick(Folders()));
            if (Path.Exists(path)) return;
            var folder = _random.Next(2) == 0;
            if (folder) Directory.CreateDirectory(path); else File.WriteAllText(path, new string('x', _random.Next(1, 50)));
            Event($"create {Short(path)}", () => _index.ObserveCreate(path));
            var through = Through;
            Say($"{(folder ? "folder" : "file")} {Short(path)}{(through ? " (through)" : "")}");
            if (through) _index.ApplyCreate(path, folder);
        }

        private void Remove()
        {
            var entries = Directory.GetFileSystemEntries(_sandbox.Root, "*", SearchOption.AllDirectories);
            if (entries.Length < 3) return;
            var path = Pick(entries);
            if (Directory.Exists(path))
            {
                var had = Directory.GetFileSystemEntries(path, "*", SearchOption.AllDirectories).Reverse().ToList();
                var refused = Refused(() => Directory.Delete(path, recursive: true));
                // A watcher tells of what was in it first.
                foreach (var inside in had.Where(i => !Path.Exists(i)))
                    Event($"remove {Short(inside)}", () => _index.ObserveRemove(inside));
                if (refused) return;
            }
            else File.Delete(path);
            Event($"remove {Short(path)}", () => _index.ObserveRemove(path));
            var through = Through;
            Say($"remove {Short(path)}{(through ? " (through)" : "")}");
            if (through) _index.ApplyRemove(path);
        }

        /// <summary>Windows won't move a folder that a walk has open.</summary>
        private static bool Refused(Action change)
        {
            try { change(); return false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }

        private void Move()
        {
            var entries = Directory.GetFileSystemEntries(_sandbox.Root, "*", SearchOption.AllDirectories);
            if (entries.Length == 0) return;
            var from = Pick(entries);
            var there = _random.Next(2) == 0;
            var to = Name(there ? Path.GetDirectoryName(from)! : Pick(Folders()));
            if (Path.Exists(to) || to == from || FileIndexService.IsInside(to, from)) return;
            var isFolder = Directory.Exists(from);
            if (Refused(() => { if (isFolder) Directory.Move(from, to); else File.Move(from, to); })) return;
            // Windows reports a move to another folder as two events.
            if (there) Event($"rename {Short(from)} to {Short(to)}", () => _index.ObserveRename(from, to, Short(from), Short(to)));
            else
            {
                Event($"remove {Short(from)}", () => _index.ObserveRemove(from));
                Event($"create {Short(to)}", () => _index.ObserveCreate(to));
            }
            var through = Through;
            Say($"move {Short(from)} to {Short(to)}{(through ? " (through)" : "")}");
            if (through) _index.ApplyRename(from, to);
        }

        /// <summary>What the index holds that the disk doesn't, and the
        /// other way round, once all is delivered; null when they
        /// agree.</summary>
        public string? Difference()
        {
            lock (Did) Did.Add("everything is delivered");
            // It would be put right by a rewalk, but should not happen.
            if (_logged.FirstOrDefault(l => l.Contains("inconsistency") || l.Contains("not applied") || l.Contains("failed")) is { } trouble)
                return trouble;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                // Walks still to land may make changes of their own.
                lock (Did) Deliver(int.MaxValue);
                var disk = new DirectoryInfo(_sandbox.Root).GetFileSystemInfos("*", SearchOption.AllDirectories)
                    .Select(i => $"{Short(i.FullName)} {(i is FileInfo f ? f.Length : "folder")}").ToHashSet();
                // Every name here has one of these letters.
                var index = "abcnopqrtwx".SelectMany(c => _index.Search(c.ToString(), 100_000, CancellationToken.None))
                    .GroupBy(h => h.Id).Select(g => g.First())
                    .Select(h => $"{Short(h.Path)} {(h.IsDirectory ? "folder" : h.Size)}").ToList();
                if (_events.Count == 0 && index.Count == disk.Count && disk.SetEquals(index)) return null;
                if (clock.ElapsedMilliseconds > 5000)
                    return $"only on the disk: {string.Join(", ", disk.Except(index))}; only in the index: {string.Join(", ", index.Except(disk))}"
                        + (index.Count != index.Distinct().Count() ? "; and some twice" : "");
                Thread.Sleep(2);
            }
        }
    }

    /// <summary>INDEX_SEEDS=5000+3000 in the environment runs those
    /// instead: some of what this found took thousands.</summary>
    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 20)]
    public void TheIndexComesToSayWhatTheDiskSays(bool watched, int usual)
    {
        var (first, count) = Environment.GetEnvironmentVariable("INDEX_SEEDS")?.Split('+') is [var from, var many]
            ? (int.Parse(from), int.Parse(many)) : (0, usual);
        var wrong = new System.Collections.Concurrent.ConcurrentBag<(int Seed, string What, List<string> Did)>();
        Parallel.For(first, first + count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, seed =>
        {
            using var run = new Run(seed, watched);
            for (var i = 0; i < 60; i++)
                lock (run.Did) run.Step();
            if (run.Difference() is { } what) wrong.Add((seed, what, run.Did));
        });
        if (wrong.IsEmpty) return;
        foreach (var (seed, what, _) in wrong.OrderBy(w => w.Seed)) output.WriteLine($"seed {seed}: {what}");
        var shortest = wrong.MinBy(w => w.Did.Count);
        output.WriteLine($"seed {shortest.Seed}:\n{string.Join("\n", shortest.Did)}");
        Assert.Fail($"{wrong.Count} of {count} seeds disagree with the disk; seed {shortest.Seed}: {shortest.What}");
    }
}
