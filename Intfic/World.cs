namespace Lightspeed.Intfic;

/// <summary>What the input is for, as the world says: a line, a
/// line the reader must not see (a server's password prompt), one key
/// (a story's "press any key" or menu), or nothing at all.</summary>
internal enum InputMode { Line, Password, Key, None }

/// <summary>What a world asks a file for: a story's save, restore,
/// transcript, or data file.</summary>
internal sealed record FileAsk(bool Write, string Kind);

/// <summary>A running world: a MUD's connection, or a story's
/// interpreter. Ticked by its instance on the app thread; it reports
/// through the <see cref="IWorldHost"/> it was made with, and owns
/// nothing of the UI.</summary>
internal interface IWorld : IDisposable
{
    /// <summary>Whether the world echoes a submitted line itself, as a
    /// story's interpreter does. A MUD does not, so its instance writes
    /// "> look" into the transcript.</summary>
    bool EchoesInput { get; }

    /// <summary>Whether a line can be sent now.</summary>
    bool Accepting { get; }

    /// <summary>Send a line. Only while <see cref="Accepting"/>.</summary>
    void Submit(string text);

    /// <summary>Send one key, in <see cref="InputMode.Key"/>: a
    /// character, or one of RemGlk's names for the rest ("return",
    /// "left", "escape", "func1"...).</summary>
    void Key(string key);

    /// <summary>Drain what has arrived. Called every app tick.</summary>
    void Tick();
}

/// <summary>The instance, as its world sees it.</summary>
internal interface IWorldHost
{
    ulong Now { get; }

    /// <summary>What plays the world's sounds.</summary>
    SoundPlayer Sounds { get; }

    /// <summary>Where a story's sound files are, when they are not in the
    /// story: beside it, or beside its source. Null for nowhere yet.</summary>
    string? StoryFolder { get; }

    /// <summary>A line of the world's own text: triggers see it, then
    /// the transcript and speech.</summary>
    void Line(string text);

    /// <summary>The client's own words about the world - "Connecting...",
    /// "The story has ended." - into the transcript and spoken, never
    /// seen by triggers.</summary>
    void Notice(string text);

    /// <summary>The world's echo of what was entered: the transcript
    /// only, since the reader typed it.</summary>
    void Echo(string text);

    /// <summary>The status line, whole: one entry a line of it. Read
    /// on demand, not spoken as it changes.</summary>
    void Status(IReadOnlyList<string> lines);

    /// <summary>What the input is for from now on.</summary>
    void Input(InputMode mode);

    /// <summary>The world wants a file named. The answer is the path,
    /// or null for a cancel; it must come exactly once.</summary>
    void AskForFile(FileAsk ask, Action<string?> answer);
}
