using System.Security.Cryptography;
using System.Text;
using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The transfers of the drive layer, bound to one app: the calls that
/// move bytes and take a continuation, the way <c>Confirm</c> does.
/// Each runs its work on a worker for a remote drive (inline for a
/// local one) and waits for it up to the drive's dialog budget, so a
/// transfer that makes the budget delivers its <see cref="Outcome{T}"/>
/// inside the call, in the caller's own tick; one that outlives it
/// gets a progress dialog with Cancel and delivers later, from a
/// ticker, with <see cref="Outcome{T}.Deferred"/> set. Presentation is
/// owned here: a failure shows the common error dialog before the
/// callback runs, a cancel shows nothing. See
/// docs/architecture.md, section 5.3.
/// </summary>
public sealed class DriveTransfers
{
    private const uint PollMs = 50;

    private readonly Drives _drives;
    private readonly SruiApp _app;

    internal DriveTransfers(Drives drives, SruiApp app)
    {
        _drives = drives;
        _app = app;
    }

    /// <summary>Whether a failure shows the error dialog. A caller that
    /// summarises many transfers in one line turns it off.</summary>
    public bool AnnounceFailures { get; set; } = true;

    /// <summary>The bytes of a file, touching no disk on the way. Bytes
    /// the shell just read for this path (<see cref="ReadAhead"/>) are
    /// delivered inline, with no second download.</summary>
    public void Read(string path, Action<Outcome<byte[]>> onDone)
    {
        if (!Drives.IsLocal(path) && _drives.TakeHandOff(path) is { } handed)
        {
            Run("Reading", path, new[] { path }, (_, _) => handed, onDone);
            return;
        }
        Run("Downloading", path, new[] { path },
            (progress, token) => _drives.Of(path).Read(path, progress, token), onDone);
    }

    /// <summary>Read a remote file on behalf of a program about to be
    /// spawned on it, and keep the bytes for that program's own
    /// <see cref="Read"/>. The value is the path.</summary>
    internal void ReadAhead(string path, Action<Outcome<string>> onDone) =>
        Run("Downloading", path, new[] { path }, (progress, token) =>
        {
            _drives.HandOff(path, _drives.Of(path).Read(path, progress, token));
            return path;
        }, onDone);

    /// <summary>Write bytes to a file. The value is the path.</summary>
    public void Write(string path, byte[] bytes, Action<Outcome<string>> onDone)
    {
        _drives.TakeHandOff(path);
        Run("Uploading", path, new[] { path }, (_, token) =>
        {
            _drives.Of(path).Write(path, bytes, token);
            return path;
        }, onDone);
    }

    /// <summary>A real file for a consumer that needs one - the audio
    /// decoders, an external program. A local path is returned as it
    /// is; a remote file is fetched into the cache, once per version,
    /// and the cache path returned (docs/architecture.md, section
    /// 5.4).</summary>
    public void Materialize(string path, Action<Outcome<string>> onDone) =>
        Run("Downloading", path, new[] { path }, (progress, token) =>
        {
            if (Drives.IsLocal(path))
                return path;
            return Fetch(path, progress, token);
        }, onDone);

    /// <summary>A real file for an external program, which may save
    /// it: a local path as it is, a remote file checked out under its
    /// own name with a ticket that sends the saves back
    /// (docs/architecture.md, section 5.9).</summary>
    public void CheckOut(string path, Action<Outcome<string>> onDone) =>
        Run("Downloading", path, new[] { path }, (progress, token) =>
            Drives.IsLocal(path) ? path : _drives.Tickets.CheckOut(path, progress, token), onDone);

    /// <summary>Warm the cache with a remote file - the next track,
    /// say - on a worker with no wait, no dialog, and no word about
    /// failure: the <see cref="Materialize"/> that follows finds it
    /// there, or fetches it itself. A local path is nothing to do.</summary>
    public void Prefetch(string path)
    {
        if (Drives.IsLocal(path))
            return;
        Task.Factory.StartNew(() =>
        {
            try
            {
                Fetch(path, null, CancellationToken.None);
            }
            catch (Exception e) when (e is DriveException or IOException or UnauthorizedAccessException)
            {
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Copy a file or a directory tree, within a drive or
    /// across drives. The value is the destination.</summary>
    public void Copy(string source, string destination, Action<Outcome<string>> onDone) =>
        Run("Copying", source, new[] { source, destination }, (progress, token) =>
        {
            CopyTree(_drives, source, destination, progress, token);
            return destination;
        }, onDone);

    /// <summary>Move a file or a directory tree: a rename within a
    /// drive, a copy and a delete across drives.</summary>
    public void Move(string source, string destination, Action<Outcome<string>> onDone) =>
        Run("Moving", source, new[] { source, destination }, (progress, token) =>
        {
            if (Drives.SameDrive(source, destination))
            {
                _drives.Of(source).Rename(source, destination, token);
            }
            else
            {
                CopyTree(_drives, source, destination, progress, token);
                _drives.Of(source).Delete(source, token);
            }
            return destination;
        }, onDone);

    /// <summary>Any long piece of work with the transfer conventions -
    /// a worker, the bounded wait, the progress dialog after
    /// <paramref name="dialogAfterMs"/> (zero opens it at once), Cancel,
    /// the error dialog - that is not a drive operation: fetching
    /// rclone, say. The label is the dialog's whole line.</summary>
    public void Background<T>(string label, Func<IProgress<long>?, CancellationToken, T> work,
        Action<Outcome<T>> onDone, int dialogAfterMs = 750) =>
        RunOnWorker(label, work, onDone, dialogAfterMs);

    // -- The gate --

    private void Run<T>(string verb, string subject, string[] paths,
        Func<IProgress<long>?, CancellationToken, T> op, Action<Outcome<T>> onDone)
    {
        var budget = int.MaxValue;
        var local = true;
        foreach (var path in paths)
        {
            IDrive drive;
            try
            {
                drive = _drives.Of(path);
            }
            catch (DriveException e)
            {
                Deliver(Outcome<T>.Fail(e.Message), onDone);
                return;
            }
            if (drive.IsLocal)
                continue;
            local = false;
            budget = Math.Min(budget, drive.DialogAfterMs);
        }

        if (local)
        {
            Outcome<T> outcome;
            try
            {
                outcome = Outcome<T>.Complete(Drives.Fold(() => op(null, CancellationToken.None)));
            }
            catch (DriveException e)
            {
                outcome = Outcome<T>.Fail(e.Message);
            }
            Deliver(outcome, onDone);
            return;
        }

        RunOnWorker($"{verb} {Drives.DisplayName(subject)}", op, onDone, budget);
    }

    /// <summary>The work on a worker; the app thread waits for it up
    /// to the budget - a bounded blocking wait, not a spin - and
    /// delivers inside the call when it makes it, so the caller's tick
    /// is the tick the result lands in and no program needs a pending
    /// state for the common case. Past the budget the progress dialog
    /// opens and the result lands from a ticker, later.</summary>
    private void RunOnWorker<T>(string label, Func<IProgress<long>?, CancellationToken, T> op,
        Action<Outcome<T>> onDone, int budget)
    {
        var cancel = new CancellationTokenSource();
        // A dedicated thread, as in Drives.Run: transfers can be long,
        // and the pool is everyone's.
        var task = Task.Factory.StartNew(() => op(null, cancel.Token), cancel.Token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

        if (budget > 0)
        {
            bool finished;
            try
            {
                finished = task.Wait(budget);
            }
            catch (AggregateException)
            {
                finished = true;
            }
            if (finished)
            {
                cancel.Dispose();
                Deliver(OutcomeOf(task), onDone);
                return;
            }
        }

        Dialog? dialog = null;
        void OpenDialog()
        {
            dialog = _app.OpenDialog();
            _ = new Label(dialog, label);
            var cancelButton = new Button(dialog, "Cancel");
            // Nothing is said: the user pressed Cancel, and the dialog
            // closing when the work stops is the confirmation.
            cancelButton.Activated += cancel.Cancel;
            _app.SetCancel(cancelButton);
            dialog.AnnounceOpened();
        }
        // The dialog opens inside this call, so a dialog whose accept
        // started the work stays open under it (the cascade) and
        // nothing beneath is re-read in between.
        OpenDialog();
        var ticker = _app.StartTicker(PollMs);
        ticker.Tick += () =>
        {
            if (!task.IsCompleted)
                return;
            ticker.Stop();
            cancel.Dispose();
            var outcome = OutcomeOf(task);
            outcome.Deferred = true;
            // Deliver, then close: the restore reads what the outcome
            // changed.
            Deliver(outcome, onDone);
            dialog?.Close();
        };
    }

    private static Outcome<T> OutcomeOf<T>(Task<T> task)
    {
        if (task.IsCanceled || task.Exception?.InnerException is OperationCanceledException)
            return Outcome<T>.Cancel();
        if (task.Exception is { } failure)
            return Outcome<T>.Fail(Drives.Folded(failure).Message);
        return Outcome<T>.Complete(task.Result);
    }

    private void Deliver<T>(Outcome<T> outcome, Action<Outcome<T>> onDone)
    {
        if (!outcome.Completed && !outcome.Cancelled && AnnounceFailures)
            _app.ShowMessage(outcome.Message);
        onDone(outcome);
    }

    // -- Trees --

    internal static void CopyTree(Drives drives, string source, string destination,
        IProgress<long>? progress, CancellationToken token)
    {
        var from = drives.Of(source);
        var to = drives.Of(destination);
        var entry = from.Stat(source, token) ?? throw new DriveException("Not found");
        if (entry.IsDirectory)
        {
            to.CreateDirectory(destination, token);
            foreach (var child in from.List(source, token))
            {
                token.ThrowIfCancellationRequested();
                CopyTree(drives, Drives.Combine(source, child.Name),
                    Drives.Combine(destination, child.Name), progress, token);
            }
            return;
        }
        if (Drives.SameDrive(source, destination))
        {
            from.CopyFile(source, destination, token);
            return;
        }
        var staging = Path.Combine(Path.GetTempPath(), "lightspeed-" + Guid.NewGuid().ToString("N"));
        try
        {
            from.Download(source, staging, progress, token);
            to.Upload(staging, destination, progress, token);
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }

    // -- The cache --

    private string Fetch(string path, IProgress<long>? progress, CancellationToken token)
    {
        var drive = _drives.Of(path);
        var entry = drive.Stat(path, token) ?? throw new DriveException("Not found");
        if (entry.IsDirectory)
            throw new DriveException($"{entry.Name} is a folder");
        var key = $"{drive.Name}|{path}|{entry.Size}|{entry.Modified?.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        var local = Path.Combine(_drives.CacheDirectory, hash + Path.GetExtension(entry.Name));
        if (File.Exists(local))
        {
            // Our own "last used" stamp: NTFS does not keep access
            // times by default.
            File.SetLastWriteTimeUtc(local, DateTime.UtcNow);
            return local;
        }
        Directory.CreateDirectory(_drives.CacheDirectory);
        // A part name of its own: a prefetch and a materialize of the
        // same file may overlap, and the last move wins with the same
        // bytes.
        var part = local + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            drive.Download(path, part, progress, token);
            File.Move(part, local, overwrite: true);
        }
        finally
        {
            if (File.Exists(part))
                File.Delete(part);
        }
        Evict(keep: local);
        return local;
    }

    /// <summary>Drop least recently used cache files until the cache
    /// fits its setting; the file just fetched is never dropped.</summary>
    private void Evict(string keep)
    {
        var files = new DirectoryInfo(_drives.CacheDirectory)
            .EnumerateFiles()
            .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToList();
        var total = files.Sum(f => f.Length);
        foreach (var file in files)
        {
            if (total <= _drives.CacheBytes)
                break;
            if (string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                file.Delete();
                total -= file.Length;
            }
            catch (IOException)
            {
                // In use; try again next time.
            }
        }
    }
}
