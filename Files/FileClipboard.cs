namespace Lightspeed.Files;

/// <summary>The Windows clipboard as far as files go. The real one is
/// <see cref="WindowsFileClipboard"/>; a test has a fake or none.</summary>
public interface ISystemFileClipboard
{
    /// <summary>Goes up each time another program copies or cuts
    /// files.</summary>
    int ForeignCopies { get; }

    bool HasFiles { get; }

    /// <summary>Whether nothing at all is on it, text included.</summary>
    bool IsEmpty { get; }

    /// <summary>The files on it, or null when it could not be
    /// read.</summary>
    (IReadOnlyList<string> Paths, bool Cut)? Read();

    void Write(IReadOnlyList<string> paths, bool cut);

    /// <summary>Take the files off. Anything else is left.</summary>
    void Clear();
}

/// <summary>The file clipboard: which paths are staged and whether the
/// paste moves them. One per process (<see cref="Shared"/>) - copying
/// in one pane and pasting in another is the whole point. With
/// <see cref="System"/> set it is one clipboard with Windows' own: the
/// last files copied anywhere are what both hold
/// (docs/architecture.md, section 5.10). Text copied since leaves files
/// staged here alone. The app thread's.</summary>
public sealed class FileClipboard
{
    public static FileClipboard Shared { get; } = new();

    private IReadOnlyList<string> _paths = Array.Empty<string>();
    private bool _cut;
    private ISystemFileClipboard? _system;

    /// <summary>The foreign copies already taken account of.</summary>
    private int _copies;

    /// <summary>Another program's files are on the clipboard. They are
    /// read when asked for, never before: a program may have to produce
    /// them first.</summary>
    private bool _foreign;
    private bool _read;

    public ISystemFileClipboard? System
    {
        get => _system;
        set
        {
            _system = value;
            _copies = 0;
            _foreign = false;
        }
    }

    public IReadOnlyList<string> Paths
    {
        get
        {
            Read();
            return _paths;
        }
    }

    public bool Cut
    {
        get
        {
            Read();
            return _cut;
        }
    }

    public bool IsEmpty
    {
        get
        {
            Sync();
            return !_foreign && _paths.Count == 0;
        }
    }

    public void SetCopy(IReadOnlyList<string> paths) => Set(paths, cut: false);

    public void SetCut(IReadOnlyList<string> paths) => Set(paths, cut: true);

    public void Clear()
    {
        Forget();
        _system?.Clear();
    }

    private void Set(IReadOnlyList<string> paths, bool cut)
    {
        Forget();
        _paths = paths;
        _cut = cut;
        if (_system is null)
            return;
        _system.Write(paths, cut);
        _copies = _system.ForeignCopies;
    }

    private void Forget()
    {
        _paths = Array.Empty<string>();
        _cut = false;
        _foreign = false;
        _read = false;
    }

    private void Sync()
    {
        if (_system is null)
            return;
        if (_system.ForeignCopies != _copies)
        {
            _copies = _system.ForeignCopies;
            Forget();
            _foreign = true;
        }
        // Files that were never ours go when something replaces them.
        // A cut of ours goes when the clipboard was emptied, which is
        // what a program does once it has moved the files.
        if (_foreign ? !_system.HasFiles : _cut && _system.IsEmpty)
            Forget();
    }

    private void Read()
    {
        Sync();
        if (!_foreign || _read || _system?.Read() is not { } files)
            return;
        (_paths, _cut) = files;
        _read = true;
    }
}
