using Lightspeed.Core;
using Srui.Testing;

namespace Lightspeed.Testing;

/// <summary>A temp folder with a <see cref="FileIndexService"/> over
/// it, for tests of anything that browses, opens, or searches files.
/// Lay out files and folders, then read <see cref="Index"/>: it is
/// started and ready on first use, having walked whatever was laid out
/// by then. Files added afterwards reach the index through its watcher,
/// as they would for a user. Disposing removes the folder.</summary>
public sealed class IndexSandbox : IDisposable
{
    /// <summary>The folder, and the index's one root.</summary>
    public string Root { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "lightspeed-sandbox-" + Guid.NewGuid().ToString("N"));

    private FileIndexService? _index;

    /// <summary>The drive registry the index carries: local only by
    /// default; a test adds a <see cref="FakeDrive"/> before first
    /// reading <see cref="Index"/>, and hands the same instance to its
    /// <see cref="ShellTestUi"/>.</summary>
    public Drives Drives { get; }

    public IndexSandbox(Drives? drives = null)
    {
        // The cache sits beside the root, not under it, so the index
        // never walks it.
        Drives = drives ?? new Drives(cacheDirectory: Root + "-cache");
        Directory.CreateDirectory(Root);
    }

    /// <summary>The index over <see cref="Root"/>, started and ready.</summary>
    public FileIndexService Index => _index ??= Start();

    /// <summary>The full path of something under the root.</summary>
    public string Path(string relative) => System.IO.Path.Combine(Root, relative);

    /// <summary>Write a text file under the root, creating folders on
    /// the way. Returns its full path.</summary>
    public string File(string relative, string content = "")
    {
        var path = Path(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Write a binary file under the root. Returns its full path.</summary>
    public string Bytes(string relative, byte[] content)
    {
        var path = Path(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Create a folder under the root. Returns its full path.</summary>
    public string Folder(string relative)
    {
        var path = Path(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    private FileIndexService Start()
    {
        var index = new FileIndexService(new[] { Root }, drives: Drives);
        index.Start();
        Poll.Until(() => index.IsReady, "the index to walk the sandbox");
        return index;
    }

    public void Dispose()
    {
        _index?.Dispose();
        Delete(Root);
        Delete(Root + "-cache");
    }

    /// <summary>A program may still be reading a file on a worker when the
    /// test ends, so give it a moment to finish.</summary>
    private static void Delete(string folder)
    {
        for (var tries = 1; Directory.Exists(folder); tries++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 50) { Thread.Sleep(100); }
        }
    }
}
