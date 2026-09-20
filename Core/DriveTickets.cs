using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>One remote file out with an external program: where its
/// copy is, and what the copy and the server's file looked like when
/// the two were last in step.</summary>
public sealed class DriveTicket
{
    public string Remote { get; set; } = "";
    public string Local { get; set; } = "";

    /// <summary>The copy's length and write time when it last matched
    /// the server. A copy that differs has a save to send.</summary>
    public long Length { get; set; }
    public long WrittenTicks { get; set; }

    /// <summary>The server's file as of then. A server file that
    /// differs was changed by someone else.</summary>
    public long? RemoteSize { get; set; }
    public long? RemoteModifiedTicks { get; set; }

    /// <summary>When the file was last opened through the ticket.</summary>
    public long OpenedTicks { get; set; }

    /// <summary>"report.docx to nas": what an announcement calls it.</summary>
    [JsonIgnore]
    public string Spoken => $"{Drives.DisplayName(Remote)} to {Drives.DriveName(Remote)}";
}

public sealed class DriveTicketDocument
{
    public List<DriveTicket> Tickets { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DriveTicketDocument))]
public sealed partial class DriveTicketJsonContext : JsonSerializerContext
{
}

/// <summary>What <see cref="DriveTickets.Poll"/> has to tell the user.</summary>
public abstract record TicketEvent(DriveTicket Ticket)
{
    public sealed record Uploaded(DriveTicket Ticket) : TicketEvent(Ticket);

    public sealed record Failed(DriveTicket Ticket, string Message) : TicketEvent(Ticket);

    /// <summary>The server's file changed after the copy was taken.
    /// Nothing was sent: <see cref="DriveTickets.Overwrite"/> or
    /// <see cref="DriveTickets.Keep"/> is the user's answer.</summary>
    public sealed record Conflict(DriveTicket Ticket) : TicketEvent(Ticket);
}

/// <summary>
/// Remote files out with external programs (the repository CLAUDE.md,
/// section 5.9). An external program needs a real file, and gives no
/// word when it saves one. So opening a remote file externally checks
/// it out: a copy under the file's own name - it is what the program's
/// title bar reads - in a folder of its own beside the cache, and a
/// ticket that ties the copy to the remote path. The copies are looked
/// at every couple of seconds (a handful of stats; no watcher, and the
/// index never sees this folder), and one that has changed and then
/// held still for a poll is uploaded over the remote file, unless that
/// changed too, which is the user's call. A ticket is good for every
/// save of its one file, not just the first, and is on disk, so a save
/// made while Lightspeed was closed goes up at the next start.
/// </summary>
public sealed class DriveTickets
{
    /// <summary>A clean ticket not opened for this long is retired and
    /// its copy deleted.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private const int RetryMs = 60_000;

    private readonly Drives _drives;
    private readonly object _lock = new();
    private readonly List<DriveTicket> _tickets = new();
    private readonly List<TicketEvent> _events = new();
    private readonly HashSet<DriveTicket> _uploading = new();
    private readonly HashSet<DriveTicket> _asked = new();
    private readonly Dictionary<DriveTicket, (long Length, long Written)> _seen = new();
    private readonly Dictionary<DriveTicket, long> _retryAt = new();
    private long _lastPollMs = long.MinValue / 2;
    private bool _loaded;

    internal DriveTickets(Drives drives, string directory)
    {
        _drives = drives;
        Directory = directory;
    }

    /// <summary>Where the copies live: drive, then a folder per remote
    /// folder, then the file under its own name.</summary>
    public string Directory { get; }

    /// <summary>How often <see cref="Poll"/> really looks.</summary>
    public int PollIntervalMs { get; set; } = 2000;

    private string DocumentPath => Path.Combine(Directory, "tickets.json");

    public IReadOnlyList<DriveTicket> All
    {
        get
        {
            lock (_lock)
            {
                Load();
                return _tickets.ToList();
            }
        }
    }

    /// <summary>The local copy's path for a remote file: the same one
    /// every time, so a second open finds the first one's copy.</summary>
    public string LocalPathFor(string remote)
    {
        var drive = Drives.DriveName(remote) ?? "";
        var folder = Drives.Parent(remote) ?? drive;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..8];
        return Path.Combine(Directory, drive, hash, Drives.DisplayName(remote));
    }

    /// <summary>Fetch a remote file for an external program and issue
    /// its ticket. Blocks; runs under <see cref="DriveTransfers.CheckOut"/>.
    /// A copy with a save still to send is handed back as it is, and
    /// one the server has not moved on from is not fetched again.</summary>
    internal string CheckOut(string remote, IProgress<long>? progress, CancellationToken token)
    {
        var drive = _drives.Of(remote);
        var entry = drive.Stat(remote, token) ?? throw new DriveException("Not found");
        if (entry.IsDirectory)
            throw new DriveException($"{entry.Name} is a folder");
        var local = LocalPathFor(remote);
        DriveTicket? ticket;
        lock (_lock)
        {
            Load();
            ticket = _tickets.FirstOrDefault(t => string.Equals(t.Remote, remote, StringComparison.Ordinal));
        }
        if (ticket is not null && File.Exists(local))
        {
            var unsent = IsDirty(ticket);
            var current = ticket.RemoteSize == entry.Size
                && ticket.RemoteModifiedTicks == entry.Modified?.Ticks;
            if (unsent || current)
            {
                lock (_lock)
                {
                    ticket.OpenedTicks = DateTime.UtcNow.Ticks;
                    Save();
                }
                return local;
            }
        }

        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        var part = local + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            drive.Download(remote, part, progress, token);
            File.Move(part, local, overwrite: true);
        }
        finally
        {
            if (File.Exists(part))
                File.Delete(part);
        }
        var info = new FileInfo(local);
        lock (_lock)
        {
            if (ticket is null)
            {
                ticket = new DriveTicket { Remote = remote, Local = local };
                _tickets.Add(ticket);
            }
            ticket.Length = info.Length;
            ticket.WrittenTicks = info.LastWriteTimeUtc.Ticks;
            ticket.RemoteSize = entry.Size;
            ticket.RemoteModifiedTicks = entry.Modified?.Ticks;
            ticket.OpenedTicks = DateTime.UtcNow.Ticks;
            _seen.Remove(ticket);
            _asked.Remove(ticket);
            Save();
        }
        return local;
    }

    private static bool IsDirty(DriveTicket ticket)
    {
        var info = new FileInfo(ticket.Local);
        return info.Exists
            && (info.Length != ticket.Length || info.LastWriteTimeUtc.Ticks != ticket.WrittenTicks);
    }

    /// <summary>Look at the copies, start the uploads that are due, and
    /// hand back what has happened since the last call. The app
    /// thread's; cheap enough for every tick, and throttles itself.</summary>
    public IReadOnlyList<TicketEvent> Poll()
    {
        var now = Environment.TickCount64;
        lock (_lock)
        {
            if (now - _lastPollMs >= PollIntervalMs)
            {
                _lastPollMs = now;
                Load();
                foreach (var ticket in _tickets)
                    Look(ticket, now);
            }
            if (_events.Count == 0)
                return Array.Empty<TicketEvent>();
            var events = _events.ToList();
            _events.Clear();
            return events;
        }
    }

    private void Look(DriveTicket ticket, long now)
    {
        if (_uploading.Contains(ticket) || _asked.Contains(ticket))
            return;
        // A missing copy is a save in progress as often as not: Office
        // writes beside the file and renames over it.
        var info = new FileInfo(ticket.Local);
        if (!info.Exists)
            return;
        var stamp = (info.Length, info.LastWriteTimeUtc.Ticks);
        if (stamp == (ticket.Length, ticket.WrittenTicks))
        {
            _seen.Remove(ticket);
            return;
        }
        // Changed, and the same for two looks running: the write is over.
        if (!_seen.TryGetValue(ticket, out var seen) || seen != stamp)
        {
            _seen[ticket] = stamp;
            return;
        }
        if (_retryAt.TryGetValue(ticket, out var retryAt) && now < retryAt)
            return;
        Start(ticket, force: false);
    }

    /// <summary>The user's yes to a conflict: send the copy anyway.</summary>
    public void Overwrite(DriveTicket ticket)
    {
        lock (_lock)
        {
            _asked.Remove(ticket);
            Start(ticket, force: true);
        }
    }

    /// <summary>The user's no: the server's file stands. The copy is
    /// left as it is and not offered again until it is saved again.</summary>
    public void Keep(DriveTicket ticket)
    {
        lock (_lock)
        {
            _asked.Remove(ticket);
            var info = new FileInfo(ticket.Local);
            if (info.Exists)
            {
                ticket.Length = info.Length;
                ticket.WrittenTicks = info.LastWriteTimeUtc.Ticks;
                Save();
            }
        }
    }

    private void Start(DriveTicket ticket, bool force)
    {
        _uploading.Add(ticket);
        Task.Factory.StartNew(() => Upload(ticket, force), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Upload(DriveTicket ticket, bool force)
    {
        TicketEvent? result;
        var staging = Path.Combine(Path.GetTempPath(), "lightspeed-" + Guid.NewGuid().ToString("N"));
        try
        {
            var none = CancellationToken.None;
            var drive = _drives.Of(ticket.Remote);
            var before = drive.Stat(ticket.Remote, none);
            var moved = before is not null
                && (before.Size != ticket.RemoteSize || before.Modified?.Ticks != ticket.RemoteModifiedTicks);
            if (moved && !force)
            {
                lock (_lock)
                {
                    _uploading.Remove(ticket);
                    _asked.Add(ticket);
                    _events.Add(new TicketEvent.Conflict(ticket));
                }
                return;
            }
            // Through a copy of our own: the program usually still has
            // the file open, and shares it for reading at best.
            long length, written;
            using (var source = new FileStream(ticket.Local, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var target = File.Create(staging))
            {
                var info = new FileInfo(ticket.Local);
                length = info.Length;
                written = info.LastWriteTimeUtc.Ticks;
                source.CopyTo(target);
            }
            drive.Upload(staging, ticket.Remote, null, none);
            var after = drive.Stat(ticket.Remote, none);
            lock (_lock)
            {
                ticket.Length = length;
                ticket.WrittenTicks = written;
                ticket.RemoteSize = after?.Size;
                ticket.RemoteModifiedTicks = after?.Modified?.Ticks;
                _retryAt.Remove(ticket);
                Save();
            }
            result = new TicketEvent.Uploaded(ticket);
        }
        catch (Exception e) when (e is DriveException or IOException or UnauthorizedAccessException)
        {
            // Said once; tried again quietly, since the save is still
            // only here.
            bool first;
            lock (_lock)
            {
                first = !_retryAt.ContainsKey(ticket);
                _retryAt[ticket] = Environment.TickCount64 + RetryMs;
            }
            result = first ? new TicketEvent.Failed(ticket, Drives.Folded(e).Message) : null;
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
        lock (_lock)
        {
            _uploading.Remove(ticket);
            if (result is not null)
                _events.Add(result);
        }
    }

    // -- The document --

    private void Load()
    {
        if (_loaded)
            return;
        _loaded = true;
        try
        {
            if (File.Exists(DocumentPath))
            {
                var document = JsonSerializer.Deserialize(File.ReadAllText(DocumentPath),
                    DriveTicketJsonContext.Default.DriveTicketDocument);
                if (document is not null)
                    _tickets.AddRange(document.Tickets);
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
        // Retire what is finished with: the copy gone, or clean and
        // not opened in a week. A copy with a save to send is kept.
        var cutoff = DateTime.UtcNow.Subtract(Lifetime).Ticks;
        var retired = _tickets.Where(t => !File.Exists(t.Local)
            || (t.OpenedTicks < cutoff && !IsDirty(t))).ToList();
        foreach (var ticket in retired)
        {
            _tickets.Remove(ticket);
            try
            {
                if (File.Exists(ticket.Local))
                    File.Delete(ticket.Local);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        if (retired.Count > 0)
            Save();
    }

    private void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(DocumentPath, JsonSerializer.Serialize(
                new DriveTicketDocument { Tickets = _tickets.ToList() },
                DriveTicketJsonContext.Default.DriveTicketDocument));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
