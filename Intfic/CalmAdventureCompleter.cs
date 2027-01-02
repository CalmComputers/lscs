using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>What can be written at a place in a CalmAdventure source.
/// CalmAdventure itself is asked (<c>src\complete.rs</c> there): only it
/// can say what a line means, and a library or a game says what its own
/// names are, in the group <c>autocomplete</c>. It keeps the game it read
/// last, so it is asked again at each word.</summary>
internal sealed class CalmAdventureCompleter : Completer
{
    /// <summary>How long a list is worth waiting for. Reading a game runs the
    /// lines of it, so one could go round for ever.</summary>
    private const int Patience = 3000;

    /// <summary>How long to leave a game alone after that.</summary>
    private const int Pause = 30_000;

    private readonly object _lock = new();
    private CalmAdventureSession? _session;
    private (string Path, DateTime Written) _from;
    private long _notBefore;

    protected override StringComparer Names => StringComparer.OrdinalIgnoreCase;

    // There is nothing for the shared parts to read.
    protected override FileSymbols Scan(string text) => FileSymbols.None;
    protected override string ReadFile(string path) => "";
    protected override IReadOnlyList<Symbol> BuiltIn => [];
    protected override (List<string> Files, List<string> Folders) Libraries(CompletionRequest request) => ([], []);
    protected override CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers) =>
        new(_ => null, null, [], []);
    protected override Func<Symbol, Call?> Calling(FileSymbols file, string text, int start) => _ => null;
    protected override IReadOnlyList<string> Parameters(string takes) => [];

    // A pattern has its words around what it takes, so there is no call.
    public override string? Wanted(CompletionRequest request) => null;

    // ── The place ──

    private static bool IsPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    public override (int Start, int End) Target(string text, int at)
    {
        var (start, end) = (at, at);
        while (start > 0 && IsPart(text[start - 1])) start--;
        // A minus is no part of what is after it.
        while (start < at && text[start] == '-') start++;
        if (start < at) while (end < text.Length && IsPart(text[end])) end++;
        return (start, end);
    }

    /// <summary>In a string, what is in brackets is code.</summary>
    public override bool InText(string text, int at)
    {
        // For each string that is open, how many brackets are in its code,
        // or 0 in its words.
        var open = new Stack<int>();
        for (var i = 0; i < at; i++)
        {
            var c = text[i];
            if (open.Count > 0 && open.Peek() == 0)
            {
                if (c == '\\') i++;
                else if (c == '"') open.Pop();
                else if (c == '[') { open.Pop(); open.Push(1); }
            }
            else if (c == '"') open.Push(0);
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.IndexOf('\n', i);
                if (end < 0 || end >= at) return true;
                i = end;
            }
            else if (open.Count > 0 && c is '[' or ']')
                open.Push(open.Pop() + (c == '[' ? 1 : -1));
        }
        return open.Count > 0 && open.Peek() == 0;
    }

    // ── A name that began before the word ──

    private static string Left(CompletionItem item) => item.Name[item.Back..];

    /// <summary>After a space, what is before it may be the start of a name:
    /// "story " of "story author". <see cref="Matches"/> has only those
    /// until there is enough of the word itself.</summary>
    public override bool Worth(string line, int start, int end) =>
        Worth(line[start..end]) || (start > 0 && line[start - 1] == ' ' && !string.IsNullOrWhiteSpace(line[..start]));

    public override bool Matches(CompletionItem item, string typed) => (item.Back > 0 ? item.Back + typed.Length >= 3 : Worth(typed)) && Left(item).Length > typed.Length && Left(item).StartsWith(typed, StringComparison.OrdinalIgnoreCase);
    public override bool Whole(CompletionItem item, string typed) => Same(Left(item), typed);
    public override string Hint(CompletionItem item, string typed) => Left(item)[typed.Length..];

    public override Insertion Insert(CompletionItem item, string line, int start, int cursor)
    {
        var from = start - item.Back;
        var at = from + item.Name.Length;
        return new(from, cursor, item.Name, at, at);
    }

    // ── Asking ──

    public override void Warm(CompletionRequest request) => Ask(request, explain: false);
    public override List<CompletionItem> Complete(CompletionRequest request) => Ask(request, explain: false);

    /// <summary>Unasked, only what fits. What the line is about to define
    /// isn't among the names.</summary>
    public override List<CompletionItem> Offer(CompletionRequest request) =>
        InText(request.Files[request.Current].Text, request.Cursor) ? [] : Ask(request, explain: false).FindAll(i => i.Rank < 3);

    public override string? Explain(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var (start, end) = Target(text, request.Cursor < text.Length && IsPart(text[request.Cursor]) ? request.Cursor + 1 : request.Cursor);
        return start == end || InText(text, request.Cursor) ? null : Ask(request with { Cursor = end }, explain: true).FirstOrDefault()?.Explained();
    }

    /// <summary>What CalmAdventure says, or nothing if it can't be asked:
    /// whatever is wrong is said when the game is compiled.</summary>
    private List<CompletionItem> Ask(CompletionRequest request, bool explain)
    {
        lock (_lock)
        {
            if (Environment.TickCount64 < _notBefore) return [];
            try
            {
                var path = Interpreters.Locate(Interpreters.CalmAdventure, request.Settings ?? new());
                var from = (path, File.GetLastWriteTimeUtc(path));
                if (_session is null || from != _from)
                {
                    End();
                    (_session, _from) = (new CalmAdventureSession(path, ["complete"]), from);
                }
                _session.Send(Message(request, explain));
                if (_session.Next(Patience) is not { } answer)
                {
                    _notBefore = Environment.TickCount64 + Pause;
                    End();
                    return [];
                }
                if (!CalmAdventureSession.IsLast(answer)) return Items(answer);
                End();
                return [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or KeyNotFoundException)
            {
                // One from the settings may be of another version.
                End();
                return [];
            }
        }
    }

    private void End()
    {
        _session?.Dispose();
        _session = null;
    }

    private static string Message(CompletionRequest request, bool explain)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartArray("files");
            foreach (var file in request.Files)
            {
                w.WriteStartObject();
                w.WriteString("name", file.Name);
                w.WriteString("path", file.Path);
                w.WriteString("text", file.Text);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("folder", request.Folder);
            w.WriteNumber("current", request.Current);
            w.WriteNumber("at", request.Cursor);
            w.WriteBoolean("explain", explain);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static List<CompletionItem> Items(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        var items = new List<CompletionItem>();
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            var score = item.GetProperty("score").GetInt32();
            var rank = !item.GetProperty("fits").GetBoolean() ? 3 : score > 66 ? 0 : score > 33 ? 1 : 2;
            items.Add(new CompletionItem(item.GetProperty("name").GetString()!, item.GetProperty("about").GetString()!, rank)
                { Kind = SymbolKind.Variable, Comment = item.GetProperty("comment").GetString(), Back = item.GetProperty("back").GetInt32() });
        }
        return items;
    }
}
