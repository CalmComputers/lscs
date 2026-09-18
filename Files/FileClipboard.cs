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
