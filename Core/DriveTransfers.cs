using System.Security.Cryptography;
using System.Text;
using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The transfers of the drive layer, bound to one app: the calls that
/// move bytes and take a continuation, the way <c>Confirm</c> does.
/// Each runs its work on a worker for a remote drive (inline for a
/// local one), delivers its <see cref="Outcome{T}"/> on a later drain
/// - never inside the call, even when the work finished at once - and
/// owns presentation: a failure shows the common error dialog before
/// the callback runs, a cancel shows nothing, and a transfer that
/// outlives the drive's dialog budget gets a progress dialog with
/// Cancel. See the repository CLAUDE.md, section 5.3.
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

    /// <summary>The bytes of a file, touching no disk on the way - unless
    /// a <see cref="Materialize"/> of the same path just handed its
    /// copy over, which is read inline like a local file.</summary>
    public void Read(string path, Action<Outcome<byte[]>> onDone)
    {
        if (!Drives.IsLocal(path) && _drives.TakeHandOff(path) is { } handed)
        {
            Run("Reading", handed, new[] { handed },
                (_, _) => File.ReadAllBytes(handed), onDone);
            return;
        }
        Run("Downloading", path, new[] { path },
            (progress, token) => _drives.Of(path).Read(path, progress, token), onDone);
    }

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
    /// and the cache path returned (the repository CLAUDE.md, section
    /// 5.4).</summary>
    public void Materialize(string path, Action<Outcome<string>> onDone) =>
        Run("Downloading", path, new[] { path }, (progress, token) =>
        {
            if (Drives.IsLocal(path))
                return path;
            var local = Fetch(path, progress, token);
            _drives.HandOff(path, local);
            return local;
        }, onDone);

    /// <summary>Copy a file or a directory tree, within a drive or
    /// across drives. The value is the destination.</summary>
    public void Copy(string source, string destination, Action<Outcome<string>> onDone) =>
        Run("Copying", source, new[] { source, destination }, (progress, token) =>
        {
            CopyTree(source, destination, progress, token);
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
                CopyTree(source, destination, progress, token);
                _drives.Of(source).Delete(source, token);
            }
            return destination;
        }, onDone);

    /// <summary>Any long piece of work with the transfer conventions -
    /// a worker, the callback at a later drain, the progress dialog
    /// after <paramref name="dialogAfterMs"/>, Cancel, the error
    /// dialog - that is not a drive operation: fetching rclone, say.
    /// The label is the dialog's whole line.</summary>
    public void Background<T>(string label, Func<IProgress<long>?, CancellationToken, T> work,
        Action<Outcome<T>> onDone, int dialogAfterMs = 300) =>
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
                Later(Outcome<T>.Fail(e.Message), onDone);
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
            Later(outcome, onDone);
            return;
        }

        RunOnWorker($"{verb} {Drives.DisplayName(subject)}", op, onDone, budget);
    }

    private void RunOnWorker<T>(string label, Func<IProgress<long>?, CancellationToken, T> op,
        Action<Outcome<T>> onDone, int budget)
    {
        var cancel = new CancellationTokenSource();
        // A dedicated thread, as in Drives.Run: transfers can be long,
        // and the pool is everyone's.
        var task = Task.Factory.StartNew(() => op(null, cancel.Token), cancel.Token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Dialog? dialog = null;
        void OpenDialog()
        {
            dialog = _app.OpenDialog();
            _ = new Label(dialog, label);
            var cancelButton = new Button(dialog, "Cancel");
            cancelButton.Activated += () =>
            {
                cancel.Cancel();
                _app.Announce("Cancelling");
            };
            _app.SetCancel(cancelButton);
            dialog.AnnounceOpened();
        }
        // No budget: the dialog opens inside this call, so a dialog
        // whose accept started the work stays open under it (the
        // cascade) and nothing beneath is re-read in between.
        if (budget <= 0)
            OpenDialog();
        // The app's clock, not a tick count: a ticker fires once when
        // the clock jumps, not once per interval it skipped.
        var started = _app.Now;
        var ticker = _app.StartTicker(PollMs);
        ticker.Tick += () =>
        {
            if (task.IsCompleted)
            {
                ticker.Stop();
                cancel.Dispose();
                Outcome<T> outcome;
                if (task.IsCanceled || task.Exception?.InnerException is OperationCanceledException)
                    outcome = Outcome<T>.Cancel();
                else if (task.Exception is { } failure)
                    outcome = Outcome<T>.Fail(Drives.Folded(failure).Message);
                else
                    outcome = Outcome<T>.Complete(task.Result);
                outcome.Deferred = true;
                // Deliver, then close: the restore reads what the
                // outcome changed.
                Deliver(outcome, onDone);
                dialog?.Close();
                return;
            }
            if (dialog is null && _app.Now - started >= (ulong)budget)
                OpenDialog();
        };
    }

    private void Later<T>(Outcome<T> outcome, Action<Outcome<T>> onDone) =>
        _app.Post(() => Deliver(outcome, onDone));

    private void Deliver<T>(Outcome<T> outcome, Action<Outcome<T>> onDone)
    {
        if (!outcome.Completed && !outcome.Cancelled && AnnounceFailures)
            _app.ShowMessage(outcome.Message);
        onDone(outcome);
    }

    // -- Trees --

    private void CopyTree(string source, string destination, IProgress<long>? progress,
        CancellationToken token)
    {
        var from = _drives.Of(source);
        var to = _drives.Of(destination);
        var entry = from.Stat(source, token) ?? throw new DriveException("Not found");
        if (entry.IsDirectory)
        {
            to.CreateDirectory(destination, token);
            foreach (var child in from.List(source, token))
            {
                token.ThrowIfCancellationRequested();
                CopyTree(Drives.Combine(source, child.Name), Drives.Combine(destination, child.Name),
                    progress, token);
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
        var part = local + ".part";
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
