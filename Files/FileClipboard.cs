namespace Lightspeed.Files;

/// <summary>The file clipboard: which paths are staged and whether the
/// paste moves them. One per process (<see cref="Shared"/>) - copying
/// in one pane and pasting in another is the whole point. Not yet
/// bridged to the OS clipboard.</summary>
public sealed class FileClipboard
{
    public static FileClipboard Shared { get; } = new();

    public IReadOnlyList<string> Paths { get; private set; } = Array.Empty<string>();
    public bool Cut { get; private set; }
    public bool IsEmpty => Paths.Count == 0;

    public void SetCopy(IReadOnlyList<string> paths)
    {
        Paths = paths;
        Cut = false;
    }

    public void SetCut(IReadOnlyList<string> paths)
    {
        Paths = paths;
        Cut = true;
    }

    public void Clear()
    {
        Paths = Array.Empty<string>();
        Cut = false;
    }
}

/// <summary>Copy and move primitives the pane's paste uses. Throwing
/// I/O errors are the caller's to catch and speak.</summary>
internal static class FileTransfer
{
    public static void Copy(string source, string destination)
    {
        if (Directory.Exists(source))
            CopyDirectory(source, destination);
        else
            File.Copy(source, destination);
    }

    public static void Move(string source, string destination)
    {
        if (Directory.Exists(source))
        {
            try
            {
                Directory.Move(source, destination);
            }
            catch (IOException)
            {
                // Across volumes: copy, then remove the original.
                CopyDirectory(source, destination);
                Directory.Delete(source, recursive: true);
            }
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(destination, entry.Name);
            if ((entry.Attributes & FileAttributes.Directory) != 0)
                CopyDirectory(entry.FullName, target);
            else
                File.Copy(entry.FullName, target);
        }
    }
}
