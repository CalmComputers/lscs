using Lightspeed.Core;
using Lightspeed.Organizer;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The organizer as it is heard: the sort list, the Add box,
/// completing, the archive, the item view, systems opening and closing.
/// The clock is Wednesday 28 October 2026, 10 am.</summary>
public sealed class OrganizerProgramTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 10, 28, 10, 0, 0);
    private readonly IndexSandbox _sandbox = new();
    private readonly ProgramDefinition _definition;

    public OrganizerProgramTests() => _definition = OrganizerProgram.Create(_sandbox.Index, () => Now);

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() => new(_definition, TestPrograms.Program("Other"));

    private static HostedApp Start(ShellTestUi ui)
    {
        var hosted = ui.Spawn(OrganizerProgram.ProgramName)!;
        ui.Drain();
        return hosted;
    }

    /// <summary>Add items through the Add box, then come back to the
    /// list, unasserted.</summary>
    private static void Add(ShellTestUi ui, params string[] lines)
    {
        ui.Press("tab");
        foreach (var line in lines)
        {
            ui.Type(line);
            ui.Press("enter");
        }
        ui.Press("shift+tab");
        ui.Drain();
    }

    [Fact]
    public void ANewSystemIsNamedForWhenItWasMade()
    {
        using var ui = Ui();
        var hosted = ui.Spawn(OrganizerProgram.ProgramName)!;
        Assert.Equal("Oct 28 10:00, Organizer", hosted.Name);
        ui.Expect("Oct 28 10:00, Organizer", "Items list no results with help");
    }

    [Fact]
    public void AddingConfirmsWhatWasUnderstood()
    {
        using var ui = Ui();
        Start(ui);
        ui.Press("tab");
        ui.Expect("Add edit blank");
        ui.Type("physics lecture, tomorow 2 pm, high priorety");
        ui.Drain();
        ui.Press("enter");
        ui.Expect("Added, tomorrow 2 pm, high priority");
        ui.Type("buy milk");
        ui.Drain();
        ui.Press("enter");
        ui.Expect("Added");
        ui.Type("friday");
        ui.Drain();
        ui.Press("enter");
        ui.Expect("Nothing to add, only a date or priority");
    }

    [Fact]
    public void QuotesKeepADateAsContent()
    {
        using var ui = Ui();
        Start(ui);
        ui.Press("tab");
        ui.Type('"');
        ui.Expect("raw on");
        ui.Type("friday");
        ui.Drain();
        ui.Type('"');
        ui.Expect("raw off");
        ui.Press("enter");
        ui.Expect("Added");
        ui.Press("shift+tab");
        ui.Expect("Items list friday 1 of 1 with help");
    }

    [Fact]
    public void TheEmptyListIsTheAgenda()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "undated thing", "later thing, nov 20", "today thing, today 3 pm", "late thing, yesterday");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list late thing, yesterday, overdue 1 of 4 with help");
        ui.Press("down");
        ui.Expect("today thing, today 3 pm 2 of 4");
        ui.Press("down");
        ui.Expect("later thing, nov 20 3 of 4");
        ui.Press("down");
        ui.Expect("undated thing 4 of 4");
    }

    [Fact]
    public void TypingSpeaksOnlyWhenTheTopItemChanges()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow", "buy milk");
        ui.Type('m');
        ui.Expect("buy milk 1 of 2");
        ui.Type('i');
        ui.ExpectNoSpeech();
        ui.Type('l');
        ui.ExpectNoSpeech();
        ui.Press("backspace");
        ui.ExpectNoSpeech();
        ui.Press("backspace");
        ui.ExpectNoSpeech();
        ui.Press("backspace");
        ui.Expect("physics lecture, tomorrow 1 of 2");
    }

    [Fact]
    public void ACommaCommitsAndBackspaceTakesTheWholeConceptBack()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow", "buy milk", "milk physics");
        ui.Type("milk,");
        ui.Drain();
        ui.Type("phys");
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list filter milk, phys milk physics 1 of 3 with help");
        for (var i = 0; i < 4; i++)
            ui.Press("backspace");
        ui.Drain();
        // The concept being typed is gone; the next Backspace takes
        // "milk" whole.
        ui.Press("backspace");
        ui.Expect("physics lecture, tomorrow 1 of 3");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list physics lecture, tomorrow 1 of 3 with help");
    }

    [Fact]
    public void CtrlBackspaceClearsEveryConcept()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow", "buy milk");
        ui.Type("milk, cheese");
        ui.Drain();
        ui.Press("ctrl+backspace");
        ui.Expect("Cleared", "physics lecture, tomorrow 1 of 2");
    }

    [Fact]
    public void MetadataConceptsFilter()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow, high", "chemistry lab, tomorrow", "buy milk");
        // The top item is the same before and after: nothing to hear
        // but what the filter left.
        ui.Type("high,");
        ui.ExpectNoSpeech();
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list filter high physics lecture, tomorrow high 1 of 1 with help");
        ui.Press("ctrl+backspace");
        ui.Drain();
        ui.Type("overdue,");
        ui.Expect("no results");
    }

    [Fact]
    public void BackspaceAndClearWithNothingToActOnSaySo()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow", "buy milk");
        ui.Press("backspace");
        ui.Expect("Nothing to delete");
        ui.Press("ctrl+backspace");
        ui.Expect("Nothing to clear");
        // A concept that faded out is gone as the key is pressed, and
        // the list it was ordering goes back to the agenda.
        ui.Type("milk,");
        ui.Expect("buy milk 1 of 2");
        ui.Wait(630_000);
        ui.Press("backspace");
        ui.Expect("Nothing to delete", "physics lecture, tomorrow 1 of 2");
    }

    [Fact]
    public void ConceptsFadeWhenTheUserNextTypes()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow", "buy milk");
        ui.Type("milk,");
        ui.Expect("buy milk 1 of 2");
        // Three and a half half-lives: below a tenth.
        ui.Wait(630_000);
        ui.ExpectNoSpeech();
        // Reading the list does not move it.
        ui.Press("down");
        ui.Expect("physics lecture, tomorrow 2 of 2");
        ui.Press("up");
        ui.Expect("buy milk 1 of 2");
        ui.Type(' ');
        ui.Expect("physics lecture, tomorrow 1 of 2");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list physics lecture, tomorrow 1 of 2 with help");
    }

    [Fact]
    public void MeaningFindsWhatLettersDoNot()
    {
        using var ui = Ui();
        ui.Embeddings.Synonyms.Add(["physics", "mechanics"]);
        Start(ui);
        Add(ui, "buy milk, tomorrow", "physics lecture");
        ui.Type("mechanics,");
        ui.Expect("physics lecture 1 of 2");
    }

    [Fact]
    public void TheConceptBeingTypedRanksByMeaningToo()
    {
        using var ui = Ui();
        ui.Embeddings.Synonyms.Add(["physics", "mechanics"]);
        Start(ui);
        Add(ui, "buy milk, tomorrow", "physics lecture");
        ui.Type("mechanics");
        ui.Expect("physics lecture 1 of 2");
    }

    [Fact]
    public void AConceptCommittedBeforeTheModelGetsAVectorWhenItIsReady()
    {
        using var ui = Ui();
        ui.Embeddings.Synonyms.Add(["physics", "zebra"]);
        Start(ui);
        Add(ui, "buy milk, tomorrow", "physics lecture");
        ui.Embeddings.Current = EmbeddingState.Downloading;
        ui.Type("zebra,");
        ui.ExpectNoSpeech(); // buy milk, dated, still on top
        ui.Embeddings.Current = EmbeddingState.Ready;
        ui.Type("x");
        ui.Expect("physics lecture 1 of 2");
    }

    [Fact]
    public void BothConceptsBeatOne()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "thermodynamics notes", "exam timetable", "thermodynamics exam");
        ui.Type("thermodynamics, exam,");
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list filter thermodynamics, exam thermodynamics exam 1 of 3 with help");
    }

    [Fact]
    public void CompletingArchivesAndTheArchiveRestores()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "buy milk", "post letter");
        ui.Press("ctrl+d");
        ui.Expect("Done", "buy milk 1 of 1");
        ui.Type("archived,");
        ui.Expect("post letter 1 of 1");
        ui.Press("ctrl+d");
        ui.Expect("Restored", "no results");
        ui.Press("ctrl+backspace");
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list post letter 1 of 2 with help");
    }

    [Fact]
    public void CompletingARecurringItemMovesItOn()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "standup, every weekday 9 am");
        ui.Input(InputKind.SpeakFocus);
        // At 10 am today's has passed, so the next is tomorrow: what
        // "every weekday 9 am" says by itself.
        ui.Expect("Items list standup, every weekday 9 am 1 of 1 with help");
        ui.Press("ctrl+d");
        ui.Expect("Done, next friday 9 am");
    }

    [Fact]
    public void DeletingAsksFirst()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "buy milk", "post letter");
        ui.Press("delete");
        ui.Expect("Delete post letter? Yes button alt y");
        ui.Press("enter");
        ui.Expect("Items list buy milk 1 of 1 with help");
    }

    [Fact]
    public void TheItemViewEditsWhatWhenAndPriority()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow 2 pm, remind me 10 minutes before");
        ui.Press("enter");
        ui.Expect("edit physics lecture");
        ui.Type(", room 4");
        ui.Press("tab");
        ui.Expect("Notes edit multi line blank");
        ui.Type("bring");
        ui.Press("enter");
        ui.Type("calculator");
        ui.Press("tab");
        ui.Expect("When edit tomorrow 2 pm, remind me 10 minutes before");
        ui.Press("ctrl+a");
        ui.Type("friday 2 pm, for 90 minutes");
        ui.Press("tab");
        ui.Expect("Priority list none");
        ui.Press("end");
        ui.Expect("high");
        ui.Press("escape");
        ui.Expect("Items list physics lecture, room 4, friday 2 pm high 1 of 1 with help");

        ui.Press("enter");
        ui.Drain();
        ui.Press("tab");
        ui.Expect("Notes edit multi line bring");
        ui.Press("down");
        ui.Expect("calculator");
        ui.Press("tab");
        ui.Expect("When edit friday 2 pm, for 90 minutes");
    }

    [Fact]
    public void AReminderWithNothingToCountFromIsRefusedAndTheLineKept()
    {
        using var ui = Ui();
        Start(ui);
        ui.Press("tab");
        ui.Type("call mum, remind me 10 minutes before");
        ui.Press("enter");
        ui.Expect("A reminder needs a date or time");
        ui.Type(", tomorrow 5 pm");
        ui.Press("enter");
        ui.Expect("Added, tomorrow 5 pm, reminder 10 minutes before");
    }

    [Fact]
    public void RescheduleOpensTheItemOnItsWhenWithTheDateSelected()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture, tomorrow 2 pm, remind me 10 minutes before");
        ui.Press("ctrl+r");
        ui.Drain();
        ui.Type("friday 3 pm");
        ui.Press("enter");
        ui.Expect("Items list physics lecture, friday 3 pm 1 of 1 with help");
        ui.Press("enter");
        ui.Press("tab");
        ui.Press("tab");
        ui.Expect("When edit friday 3 pm, remind me 10 minutes before");
    }

    [Fact]
    public void TheSystemsDefaultRemindersJoinAnItemsOwn()
    {
        using var ui = Ui();
        Start(ui);
        ui.Press("ctrl+,");
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("tab");
        ui.Type("30 minutes before");
        ui.Press("tab");
        ui.Type("every day");
        ui.Press("enter");
        ui.Drain();
        ui.Press("tab");
        ui.Type("physics lecture, tomorrow 2 pm");
        ui.Press("enter");
        ui.Expect("Added, tomorrow 2 pm, reminder 30 minutes before, overdue every day");
        ui.Type("milk, friday, overdue 2 hours");
        ui.Press("enter");
        ui.Expect("Added, friday, overdue 2 hours");
        ui.Type("notes");
        ui.Press("enter");
        ui.Expect("Added");
    }

    [Fact]
    public void AWhenThatIsNotOneIsRefused()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "physics lecture");
        ui.Press("enter");
        ui.Press("tab");
        ui.Press("tab");
        ui.Drain();
        ui.Type("tomorrow, lunch");
        ui.Press("escape");
        ui.Expect("lunch is not a date, a time, or a reminder");
    }

    [Fact]
    public void WhenReadsBackToTheSameSchedule()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "standup, every weekday 9:30 am, for 15 minutes, remind me 5 minutes before, remind me tomorrow at 8 am");
        var store = SystemStore.Open(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".organizer"));
        try
        {
            var session = new Session(store, ui.Embeddings, () => Now);
            var schedule = Parser.Schedule(
                Concepts.Split("every weekday 9:30 am, for 15 minutes, remind me 5 minutes before, remind me tomorrow at 8 am")
                    .Select(c => Parser.Parse(c.Text, Now, ParseMode.Add)!), Now);
            var words = session.When(schedule);
            Assert.Equal("every weekday 9:30 am, for 15 minutes, remind me 5 minutes before, remind me tomorrow at 8 am", words);
            Assert.Equal(schedule, session.ParseWhen(words).Schedule);
            session.Dispose();
        }
        finally
        {
            File.Delete(store.Path);
        }
    }

    [Fact]
    public void CtrlATogglesTheArchive()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "buy milk", "post letter");
        ui.Press("ctrl+d");
        ui.Drain();
        ui.Press("ctrl+a");
        ui.Expect("Archive", "post letter 1 of 1");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list filter archived post letter 1 of 1 with help");
        ui.Press("ctrl+a");
        ui.Expect("Active items", "buy milk 1 of 1");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list buy milk 1 of 1 with help");
    }

    [Fact]
    public void CtrlVAttachesCopiedFiles()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "taxes");
        var a = _sandbox.File("a.pdf");
        var b = _sandbox.File("b.pdf");
        Lightspeed.Files.FileClipboard.Shared.Clear();
        ui.Press("ctrl+v");
        ui.Expect("No files to paste");
        Lightspeed.Files.FileClipboard.Shared.SetCopy([a, b]);
        try
        {
            ui.Press("ctrl+v");
            ui.ExpectNoSpeech();
            ui.Press("ctrl+v");
            ui.Expect("Already here");
            ui.Press("enter");
            ui.Drain();
            for (var i = 0; i < 4; i++)
                ui.Press("tab");
            ui.Expect("Files list a.pdf");
            ui.Press("delete");
            ui.Expect("b.pdf");
            ui.Press("ctrl+v");
            ui.Expect("a.pdf");
        }
        finally
        {
            Lightspeed.Files.FileClipboard.Shared.Clear();
        }
    }

    [Fact]
    public void AnEmptySystemIsNotKept()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "buy milk");
        ui.Press("ctrl+n");
        ui.Expect("no results");
        // While a system is open SQLite keeps its journal beside it; at
        // rest a system is one file.
        var folder = Path.Combine(ui.Shell.Settings.DataPath, "organizer", "systems");
        Assert.Equal(["2026-10-28 10.00.00.organizer", "2026-10-28 10.00.00 2.organizer"],
            Directory.GetFiles(folder, "*.organizer").Select(Path.GetFileName).Order().Reverse());
        // Leaving the empty one for another: it goes, the first stays.
        ui.Press("ctrl+n");
        Assert.Equal(["2026-10-28 10.00.00.organizer", "2026-10-28 10.00.00 3.organizer"],
            Directory.GetFiles(folder, "*.organizer").Select(Path.GetFileName).Order().Reverse());
    }

    [Fact]
    public void TheLastSystemOpensAgain()
    {
        using var ui = Ui();
        var first = Start(ui);
        Add(ui, "buy milk");
        first.Close();
        ui.Drain();
        Start(ui);
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list buy milk 1 of 1 with help");
    }

    [Fact]
    public void ASecondOrganizerGetsANewSystem()
    {
        using var ui = Ui();
        var first = Start(ui);
        Add(ui, "buy milk");
        var second = Start(ui);
        Assert.NotEqual(first.Name, second.Name.Replace(" 2", ""));
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Items list no results with help");
    }

    [Fact]
    public void OpeningAnOpenSystemGoesToItsOrganizer()
    {
        using var ui = Ui();
        var first = Start(ui);
        Add(ui, "buy milk");
        var path = Directory.GetFiles(Path.Combine(ui.Shell.Settings.DataPath, "organizer", "systems"), "*.organizer")[0];
        ui.Spawn("Other");
        ui.Drain();
        var again = ui.Spawn(OrganizerProgram.ProgramName, path);
        Assert.Same(first, again);
        Assert.True(first.IsActive);
        ui.Expect("Oct 28 10:00, Organizer", "Items list buy milk 1 of 1 with help");
    }

    [Fact]
    public void TheFileDialogsStartInTheDataFolderThenWhereTheyLastWere()
    {
        using var ui = Ui();
        Start(ui);
        Add(ui, "buy milk");
        ui.Press("ctrl+o");
        ui.Expect("organizer list systems 1 of 1");
        ui.Press("escape");
        ui.Drain();

        // Once a dialog has delivered from a folder, both start there.
        _sandbox.File(Path.Combine("notes", "a.txt"));
        ui.Shell.Settings.Get(OrganizerProgram.SettingsKey, OrganizerJsonContext.Default.OrganizerSettings)
            .LastFolder = _sandbox.Path("notes");
        ui.Press("ctrl+o");
        ui.Expect("notes list a.txt 1 of 1");
        ui.Press("escape");
        ui.Drain();
        ui.Press("ctrl+s");
        ui.Expect("notes list a.txt 1 of 1");
    }

    [Fact]
    public void AnotherProcessCannotOpenAHeldSystem()
    {
        var path = _sandbox.Path("held.organizer");
        using var store = SystemStore.Open(path);
        var e = Assert.Throws<SystemStoreException>(() => SystemStore.Open(path));
        Assert.Equal("That system is open in another Lightspeed", e.Message);
    }

    [Fact]
    public void AStoreKeepsEverything()
    {
        var path = _sandbox.Path("kept.organizer");
        using (var store = SystemStore.Open(path))
        {
            var item = new Item
            {
                Concepts = [new ItemConcept { Text = "physics" }],
                Schedule = Parser.Schedule([Parser.Parse("every friday 9 am", Now, ParseMode.Add)!, Parser.Parse("remind me 10 minutes before", Now, ParseMode.Add)!], Now),
                Priority = Priority.High,
                Notes = "room 4",
                Files = [@"c:\a.txt"],
                Created = Now,
                Touched = Now,
            };
            store.Add(item);
            store.PutVectors("m", [("physics", [1, -2, 3], 0.5f), ("gone", [4], 1f)]);
            store.Settings.MaxResults = 50;
            store.SaveSettings();
        }
        using (var store = SystemStore.Open(path))
        {
            var item = Assert.Single(store.Items);
            Assert.Equal("physics", item.Concepts[0].Text);
            Assert.True(store.TryGetVector("m", "  Physics ", out var vector, out var scale));
            Assert.Equal(new sbyte[] { 1, -2, 3 }, vector);
            Assert.Equal(0.5f, scale);
            // No concept says "gone", so its vector went when the system opened.
            Assert.False(store.TryGetVector("m", "gone", out _, out _));
            Assert.Equal([DayOfWeek.Friday], item.Schedule.Recurrence!.Days);
            Assert.Equal(new TimeOnly(9, 0), item.Schedule.Time);
            Assert.Equal([new Reminder(Before: TimeSpan.FromMinutes(10))], item.Schedule.Reminders);
            Assert.Equal(Priority.High, item.Priority);
            Assert.Equal("room 4", item.Notes);
            Assert.Equal([@"c:\a.txt"], item.Files);
            Assert.Equal(50, store.Settings.MaxResults);
        }
    }

    [Fact]
    public void ATextIsEmbeddedOnceHoweverManyItemsSayIt()
    {
        using var ui = Ui();
        ui.Embeddings.Current = EmbeddingState.Loading;
        Start(ui);
        Add(ui, "physics, lecture", "Physics, exam", "physics");
        ui.Embeddings.Current = EmbeddingState.Ready;
        ui.Until(() => ui.Embeddings.Embedded.Contains("exam"), "the backlog to be embedded");
        ui.Wait(1000);
        Assert.Single(ui.Embeddings.Embedded, t => t.Equals("physics", StringComparison.OrdinalIgnoreCase));
        Add(ui, "physics, homework");
        Assert.Single(ui.Embeddings.Embedded, t => t.Equals("physics", StringComparison.OrdinalIgnoreCase));
        ui.Type("physics");
        Assert.Single(ui.Embeddings.Embedded, t => t.Equals("physics", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AFormatOneSystemKeepsItsVectors()
    {
        var path = _sandbox.Path("old.organizer");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO meta VALUES ('format', '1');
                CREATE TABLE items (id INTEGER PRIMARY KEY, created TEXT NOT NULL, touched TEXT NOT NULL, archived TEXT,
                    priority INTEGER NOT NULL DEFAULT 0, schedule TEXT, notes TEXT NOT NULL DEFAULT '', files TEXT,
                    timezone TEXT NOT NULL, reminded TEXT);
                CREATE TABLE concepts (id INTEGER PRIMARY KEY, item INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
                    ord INTEGER NOT NULL, text TEXT NOT NULL, vector BLOB, scale REAL NOT NULL DEFAULT 0, model TEXT);
                INSERT INTO items (id, created, touched, timezone) VALUES (1, '2026-10-26T09:00:00.000', '2026-10-26T09:00:00.000', 'UTC');
                INSERT INTO concepts (item, ord, text, vector, scale, model) VALUES (1, 0, 'physics', x'01FE03', 0.5, 'm');
                INSERT INTO concepts (item, ord, text) VALUES (1, 1, 'lecture');
                """;
            command.ExecuteNonQuery();
        }
        using (SystemStore.Open(path))
        {
        }
        using (var store = SystemStore.Open(path))
        {
            Assert.Equal(["physics", "lecture"], Assert.Single(store.Items).ContentTexts);
            Assert.True(store.TryGetVector("m", "physics", out var vector, out var scale));
            Assert.Equal(new sbyte[] { 1, -2, 3 }, vector);
            Assert.Equal(0.5f, scale);
        }
    }

    [Fact]
    public void VectorsArriveWhenTheModelIsReady()
    {
        using var ui = Ui();
        ui.Embeddings.Current = EmbeddingState.Loading;
        Start(ui);
        Add(ui, "physics lecture");
        Assert.Empty(ui.Embeddings.Embedded);
        ui.Embeddings.Current = EmbeddingState.Ready;
        ui.Until(() => ui.Embeddings.Embedded.Contains("physics lecture"), "the backlog to be embedded");
    }

    [Fact]
    public void QuantizedCosinesAreClose()
    {
        var rng = new Random(4);
        for (var n = 0; n < 50; n++)
        {
            var a = Unit(rng);
            var b = Unit(rng);
            var exact = a.Zip(b).Sum(p => p.First * p.Second);
            var (qa, sa) = Vectors.Quantize(a);
            var (qb, sb) = Vectors.Quantize(b);
            Assert.InRange(Vectors.Cosine(qa, sa, qb, sb) - exact, -0.02, 0.02);
        }

        static float[] Unit(Random rng)
        {
            var v = Enumerable.Range(0, 384).Select(_ => (float)(rng.NextDouble() * 2 - 1)).ToArray();
            var norm = MathF.Sqrt(v.Sum(x => x * x));
            return v.Select(x => x / norm).ToArray();
        }
    }
}

