using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Lightspeed.Organizer;

/// <summary>One of an item's content concepts: its text as typed, and
/// its vector once the model has given one, quantized to bytes with one
/// scale (<see cref="Vectors"/>). The vector is derived and may be
/// missing: the text is the record.</summary>
public sealed class ItemConcept
{
    public long Id { get; set; }
    public required string Text { get; set; }
    public sbyte[]? Vector { get; set; }
    public float Scale { get; set; }

    /// <summary>The model the vector came from; a vector from another
    /// model is re-embedded.</summary>
    public string? Model { get; set; }
}

/// <summary>An item: content concepts, metadata, notes, files. Notes
/// are never embedded (the knowledge base's projects/organizer.md,
/// decision 17).</summary>
public sealed class Item
{
    public long Id { get; set; }
    public List<ItemConcept> Concepts { get; set; } = [];
    public Schedule Schedule { get; set; } = Schedule.None;
    public Priority Priority { get; set; }
    public string Notes { get; set; } = "";
    public List<string> Files { get; set; } = [];
    public DateTime Created { get; set; }

    /// <summary>When the item was last added, edited, or opened: the
    /// agenda's order for undated items.</summary>
    public DateTime Touched { get; set; }

    /// <summary>When it was completed into the archive; null while it
    /// is live.</summary>
    public DateTime? Archived { get; set; }

    /// <summary>The time zone its wall times are in: Windows' id.</summary>
    public string TimeZone { get; set; } = TimeZoneInfo.Local.Id;

    /// <summary>The moment up to which its reminders have fired.</summary>
    public DateTime? RemindedThrough { get; set; }

    public IEnumerable<string> ContentTexts => Concepts.Select(c => c.Text);
}

/// <summary>A system's own settings, kept inside its file so they
/// travel with it: how many items the list shows at most, how fast a
/// concept fades, and which model it embeds with (null for the global
/// default).</summary>
public sealed class SystemSettings
{
    public int MaxResults { get; set; } = 200;
    public double HalfLifeSeconds { get; set; } = 180;
    public string? Model { get; set; }

    /// <summary>The name a system shows when the user never gave it
    /// one: the time it was made, "Oct 26 09:11".</summary>
    public string? Name { get; set; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Schedule))]
[JsonSerializable(typeof(SystemSettings))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class StoreJsonContext : JsonSerializerContext
{
}

/// <summary>Opening a system failed in a way to say.</summary>
public sealed class SystemStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A system: one SQLite file holding its items, their concepts and
/// vectors, notes, files, schedules, and its settings. The whole system
/// is loaded into memory when opened, and every change is written as it
/// happens, so there is nothing to save and nothing lost on close.
///
/// The file is held in SQLite's exclusive locking mode for as long as
/// the store is open: the operating system then refuses a second
/// opener, which is how two shells (a Debug and a Release) are kept off
/// one system. Within one process the program's lock dictionary
/// answers first. Connections are not pooled, so closing releases the
/// file at once.
/// </summary>
public sealed class SystemStore : IDisposable
{
    public const string Extension = ".organizer";
    private const int FormatVersion = 1;

    private SqliteConnection _db;

    public string Path { get; private set; }
    public List<Item> Items { get; } = [];

    /// <summary>An item was added, updated, or deleted.</summary>
    public event Action? Changed;
    public SystemSettings Settings { get; private set; } = new();

    private SystemStore(string path, SqliteConnection db)
    {
        Path = path;
        _db = db;
    }

    /// <summary>Open a system, creating it when the file is not there.
    /// Throws <see cref="SystemStoreException"/> when another process
    /// holds it or it is not a system.</summary>
    public static SystemStore Open(string path)
    {
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var db = Connect(path);
        var store = new SystemStore(path, db);
        try
        {
            store.Lock();
            store.CreateSchema();
            store.Load();
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6)
        {
            db.Dispose();
            throw new SystemStoreException("That system is open in another Lightspeed", e);
        }
        catch (SqliteException e)
        {
            db.Dispose();
            throw new SystemStoreException("That file is not a system", e);
        }
        catch
        {
            db.Dispose();
            throw;
        }
        return store;
    }

    private static SqliteConnection Connect(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // Seconds of retrying a locked file before giving up: a
            // held system is refused in a second, not waited on.
            DefaultTimeout = 1,
        }.ToString());
        db.Open();
        return db;
    }

    /// <summary>Take the file for as long as the connection lives: in
    /// exclusive mode, the first write's lock is never given back.</summary>
    private void Lock()
    {
        Execute("PRAGMA locking_mode = EXCLUSIVE");
        Execute("PRAGMA busy_timeout = 0");
        Execute("BEGIN EXCLUSIVE");
        Execute("COMMIT");
    }

    private void CreateSchema()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS items (
                id INTEGER PRIMARY KEY,
                created TEXT NOT NULL,
                touched TEXT NOT NULL,
                archived TEXT,
                priority INTEGER NOT NULL DEFAULT 0,
                schedule TEXT,
                notes TEXT NOT NULL DEFAULT '',
                files TEXT,
                timezone TEXT NOT NULL,
                reminded TEXT);
            CREATE TABLE IF NOT EXISTS concepts (
                id INTEGER PRIMARY KEY,
                item INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
                ord INTEGER NOT NULL,
                text TEXT NOT NULL,
                vector BLOB,
                scale REAL NOT NULL DEFAULT 0,
                model TEXT);
            CREATE INDEX IF NOT EXISTS concepts_item ON concepts(item);
            """);
        if (Scalar("SELECT value FROM meta WHERE key = 'format'") is not string format)
            Execute("INSERT INTO meta (key, value) VALUES ('format', $v)", ("$v", FormatVersion.ToString()));
        else if (int.Parse(format) > FormatVersion)
            throw new SystemStoreException("That system was made by a newer Organizer");
    }

    private void Load()
    {
        if (Scalar("SELECT value FROM meta WHERE key = 'settings'") is string json)
            Settings = JsonSerializer.Deserialize(json, StoreJsonContext.Default.SystemSettings) ?? new();

        var byId = new Dictionary<long, Item>();
        using (var command = _db.CreateCommand())
        {
            command.CommandText =
                "SELECT id, created, touched, archived, priority, schedule, notes, files, timezone, reminded FROM items ORDER BY id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var item = new Item
                {
                    Id = reader.GetInt64(0),
                    Created = ReadTime(reader.GetString(1)),
                    Touched = ReadTime(reader.GetString(2)),
                    Archived = reader.IsDBNull(3) ? null : ReadTime(reader.GetString(3)),
                    Priority = (Priority)reader.GetInt32(4),
                    Schedule = reader.IsDBNull(5)
                        ? Schedule.None
                        : JsonSerializer.Deserialize(reader.GetString(5), StoreJsonContext.Default.Schedule) ?? Schedule.None,
                    Notes = reader.GetString(6),
                    Files = reader.IsDBNull(7)
                        ? []
                        : JsonSerializer.Deserialize(reader.GetString(7), StoreJsonContext.Default.ListString) ?? [],
                    TimeZone = reader.GetString(8),
                    RemindedThrough = reader.IsDBNull(9) ? null : ReadTime(reader.GetString(9)),
                };
                byId[item.Id] = item;
                Items.Add(item);
            }
        }
        using (var command = _db.CreateCommand())
        {
            command.CommandText = "SELECT id, item, text, vector, scale, model FROM concepts ORDER BY item, ord";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!byId.TryGetValue(reader.GetInt64(1), out var item))
                    continue;
                item.Concepts.Add(new ItemConcept
                {
                    Id = reader.GetInt64(0),
                    Text = reader.GetString(2),
                    Vector = reader.IsDBNull(3) ? null : FromBlob((byte[])reader.GetValue(3)),
                    Scale = reader.GetFloat(4),
                    Model = reader.IsDBNull(5) ? null : reader.GetString(5),
                });
            }
        }
    }

    public void SaveSettings() =>
        Execute("INSERT OR REPLACE INTO meta (key, value) VALUES ('settings', $v)",
            ("$v", JsonSerializer.Serialize(Settings, StoreJsonContext.Default.SystemSettings)));

    /// <summary>Write a new item and its concepts, giving them ids.</summary>
    public void Add(Item item)
    {
        using var transaction = _db.BeginTransaction();
        using (var command = _db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO items (created, touched, archived, priority, schedule, notes, files, timezone, reminded)
                VALUES ($created, $touched, $archived, $priority, $schedule, $notes, $files, $timezone, $reminded);
                SELECT last_insert_rowid();
                """;
            BindItem(command, item);
            command.Parameters.AddWithValue("$created", WriteTime(item.Created));
            item.Id = (long)command.ExecuteScalar()!;
        }
        WriteConcepts(item, transaction);
        transaction.Commit();
        Items.Add(item);
        Changed?.Invoke();
    }

    /// <summary>Write an item's fields and concepts as they now are.</summary>
    public void Update(Item item)
    {
        using var transaction = _db.BeginTransaction();
        using (var command = _db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE items SET touched = $touched, archived = $archived, priority = $priority,
                    schedule = $schedule, notes = $notes, files = $files, timezone = $timezone,
                    reminded = $reminded
                WHERE id = $id
                """;
            BindItem(command, item);
            command.Parameters.AddWithValue("$id", item.Id);
            command.ExecuteNonQuery();
        }
        using (var command = _db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM concepts WHERE item = $id";
            command.Parameters.AddWithValue("$id", item.Id);
            command.ExecuteNonQuery();
        }
        WriteConcepts(item, transaction);
        transaction.Commit();
        Changed?.Invoke();
    }

    /// <summary>Store vectors the model gave, without touching
    /// anything else about their items.</summary>
    public void WriteVectors(IEnumerable<ItemConcept> concepts)
    {
        using var transaction = _db.BeginTransaction();
        foreach (var concept in concepts)
        {
            using var command = _db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE concepts SET vector = $vector, scale = $scale, model = $model WHERE id = $id";
            command.Parameters.AddWithValue("$vector", concept.Vector is { } v ? ToBlob(v) : DBNull.Value);
            command.Parameters.AddWithValue("$scale", concept.Scale);
            command.Parameters.AddWithValue("$model", (object?)concept.Model ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", concept.Id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Delete(Item item)
    {
        Execute("DELETE FROM concepts WHERE item = $id", ("$id", item.Id));
        Execute("DELETE FROM items WHERE id = $id", ("$id", item.Id));
        Items.Remove(item);
        Changed?.Invoke();
    }

    /// <summary>
    /// Move the file to <paramref name="path"/>, which is how a system
    /// is saved under a name of the user's: the file is already
    /// everything, so saving is choosing where it lives. The lock is
    /// let go for the move and taken again at once.
    /// </summary>
    public void MoveTo(string path)
    {
        if (string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase))
            return;
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        _db.Dispose();
        try
        {
            File.Move(Path, path, overwrite: true);
            Path = path;
        }
        finally
        {
            _db = Connect(Path);
            Lock();
        }
    }

    public void Dispose() => _db.Dispose();

    private void WriteConcepts(Item item, SqliteTransaction transaction)
    {
        for (var i = 0; i < item.Concepts.Count; i++)
        {
            var concept = item.Concepts[i];
            using var command = _db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO concepts (item, ord, text, vector, scale, model)
                VALUES ($item, $ord, $text, $vector, $scale, $model);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$item", item.Id);
            command.Parameters.AddWithValue("$ord", i);
            command.Parameters.AddWithValue("$text", concept.Text);
            command.Parameters.AddWithValue("$vector", concept.Vector is { } v ? ToBlob(v) : DBNull.Value);
            command.Parameters.AddWithValue("$scale", concept.Scale);
            command.Parameters.AddWithValue("$model", (object?)concept.Model ?? DBNull.Value);
            concept.Id = (long)command.ExecuteScalar()!;
        }
    }

    private static void BindItem(SqliteCommand command, Item item)
    {
        command.Parameters.AddWithValue("$touched", WriteTime(item.Touched));
        command.Parameters.AddWithValue("$archived", item.Archived is { } a ? WriteTime(a) : DBNull.Value);
        command.Parameters.AddWithValue("$priority", (int)item.Priority);
        command.Parameters.AddWithValue("$schedule", item.Schedule.Equals(Schedule.None)
            ? DBNull.Value
            : JsonSerializer.Serialize(item.Schedule, StoreJsonContext.Default.Schedule));
        command.Parameters.AddWithValue("$notes", item.Notes);
        command.Parameters.AddWithValue("$files", item.Files.Count == 0
            ? DBNull.Value
            : JsonSerializer.Serialize(item.Files, StoreJsonContext.Default.ListString));
        command.Parameters.AddWithValue("$timezone", item.TimeZone);
        command.Parameters.AddWithValue("$reminded", item.RemindedThrough is { } r ? WriteTime(r) : DBNull.Value);
    }

    private static byte[] ToBlob(sbyte[] vector)
    {
        var blob = new byte[vector.Length];
        Buffer.BlockCopy(vector, 0, blob, 0, vector.Length);
        return blob;
    }

    private static sbyte[] FromBlob(byte[] blob)
    {
        var vector = new sbyte[blob.Length];
        Buffer.BlockCopy(blob, 0, vector, 0, blob.Length);
        return vector;
    }

    private static string WriteTime(DateTime time) => time.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTime ReadTime(string text) =>
        DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = _db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var command = _db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
