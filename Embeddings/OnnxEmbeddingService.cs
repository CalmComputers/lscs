using System.Security.Cryptography;
using Lightspeed.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Lightspeed.Embeddings;

/// <summary>
/// The shell's embeddings (Core/Embeddings.cs) over ONNX Runtime. A
/// model is fetched on first use into the profile's models folder, a
/// folder per model, each file streamed to a ".part" name, checked
/// against the size and SHA-256 the catalogue pins, and only then
/// renamed into place; a model already there is checked the same way
/// before it loads. Fetching and loading run on a worker; until a model
/// is ready, <see cref="Embed"/> answers null and callers rank without
/// it. Inference runs on the caller's thread: ONNX Runtime's sessions
/// are safe to share.
/// </summary>
public sealed class OnnxEmbeddingService : IEmbeddingService, IDisposable
{
    /// <summary>Tokens a text is cut to. Concepts are a few words; a
    /// long one keeps its start.</summary>
    private const int MaxTokens = 128;

    private readonly string _root;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly object _gate = new();

    private sealed class Entry
    {
        public EmbeddingState State = EmbeddingState.Missing;
        public string? Problem;
        public InferenceSession? Session;
        public BertTokenizer? Tokenizer;
        public bool TokenTypes;
    }

    public OnnxEmbeddingService(string root, SettingsService settings, HttpClient? http = null)
    {
        _root = root;
        _settings = settings;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public IReadOnlyList<EmbeddingModel> Models { get; } = Catalogue.All.Select(m => m.Model).ToList();

    public string DefaultModel =>
        EmbeddingSettings.From(_settings).Model is { } chosen && Catalogue.Find(chosen) is not null
            ? chosen
            : Catalogue.All[0].Model.Id;

    private string Folder(ModelSource source) => Path.Combine(_root, source.Model.Id);

    public EmbeddingState State(string model)
    {
        if (Catalogue.Find(model) is not { } source)
            return EmbeddingState.Failed;
        lock (_gate)
        {
            if (_entries.TryGetValue(model, out var entry))
                return entry.State;
        }
        // On disk but not loaded: load it now, so a model fetched in an
        // earlier session is ready without anyone asking.
        if (source.Weights is var w && File.Exists(Path.Combine(Folder(source), w.Name)))
        {
            Prepare(model);
            return State(model);
        }
        return EmbeddingState.Missing;
    }

    public string? Problem(string model)
    {
        if (Catalogue.Find(model) is null)
            return $"There is no model called {model}";
        lock (_gate)
            return _entries.TryGetValue(model, out var entry) ? entry.Problem : null;
    }

    public void Prepare(string model)
    {
        if (Catalogue.Find(model) is not { } source)
            return;
        Entry entry;
        lock (_gate)
        {
            if (_entries.TryGetValue(model, out var existing)
                && existing.State is EmbeddingState.Ready or EmbeddingState.Downloading or EmbeddingState.Loading)
                return;
            entry = new Entry { State = EmbeddingState.Loading };
            _entries[model] = entry;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var folder = Folder(source);
                Directory.CreateDirectory(folder);
                foreach (var file in new[] { source.Weights, source.Vocabulary })
                {
                    var path = Path.Combine(folder, file.Name);
                    if (File.Exists(path) && await Verified(path, file))
                        continue;
                    Set(entry, EmbeddingState.Downloading);
                    await Fetch(_http, file, path, _stop.Token);
                }
                Set(entry, EmbeddingState.Loading);
                Load(entry, source, folder);
                Set(entry, EmbeddingState.Ready);
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                lock (_gate)
                {
                    entry.Problem = Speakable(e);
                    entry.State = EmbeddingState.Failed;
                }
            }
            catch
            {
            }
        });
    }

    private void Set(Entry entry, EmbeddingState state)
    {
        lock (_gate)
            entry.State = state;
    }

    private void Load(Entry entry, ModelSource source, string folder)
    {
        var options = new SessionOptions
        {
            // One short text at a time: a thread or two is all a
            // concept needs, and the rest of the machine is the user's.
            IntraOpNumThreads = 2,
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        var session = new InferenceSession(Path.Combine(folder, source.Weights.Name), options);
        var tokenizer = BertTokenizer.Create(Path.Combine(folder, source.Vocabulary.Name),
            new BertOptions { LowerCaseBeforeTokenization = true });
        lock (_gate)
        {
            entry.Session = session;
            entry.Tokenizer = tokenizer;
            entry.TokenTypes = session.InputMetadata.ContainsKey("token_type_ids");
        }
    }

    public float[]? Embed(string model, string text)
    {
        if (Catalogue.Find(model) is not { } source)
            return null;
        InferenceSession? session;
        BertTokenizer? tokenizer;
        bool tokenTypes;
        lock (_gate)
        {
            if (!_entries.TryGetValue(model, out var entry) || entry.State != EmbeddingState.Ready)
                return null;
            session = entry.Session;
            tokenizer = entry.Tokenizer;
            tokenTypes = entry.TokenTypes;
        }
        if (session is null || tokenizer is null)
            return null;
        return Run(session, tokenizer, tokenTypes, source.Pooling, text);
    }

    internal static float[] Run(InferenceSession session, BertTokenizer tokenizer, bool tokenTypes, Pooling pooling, string text)
    {
        var ids = tokenizer.EncodeToIds(text, MaxTokens, addSpecialTokens: true, out _, out _);
        var n = ids.Count;
        var inputIds = new DenseTensor<long>(new[] { 1, n });
        var mask = new DenseTensor<long>(new[] { 1, n });
        var types = new DenseTensor<long>(new[] { 1, n });
        for (var i = 0; i < n; i++)
        {
            inputIds[0, i] = ids[i];
            mask[0, i] = 1;
        }
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
        };
        if (tokenTypes)
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", types));
        using var results = session.Run(inputs);
        var hidden = results.First().AsTensor<float>();
        var width = hidden.Dimensions[2];
        var vector = new float[width];
        if (pooling == Pooling.First)
        {
            for (var d = 0; d < width; d++)
                vector[d] = hidden[0, 0, d];
        }
        else
        {
            for (var t = 0; t < n; t++)
                for (var d = 0; d < width; d++)
                    vector[d] += hidden[0, t, d];
            for (var d = 0; d < width; d++)
                vector[d] /= n;
        }
        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm > 0)
            for (var d = 0; d < width; d++)
                vector[d] /= norm;
        return vector;
    }

    public float Similarity(string model, float cosine)
    {
        var baseline = Catalogue.Find(model)?.Model.Baseline ?? 0;
        return Math.Max(0, (cosine - baseline) / (1 - baseline));
    }

    // ── Fetching ──

    /// <summary>Fetch one file to <paramref name="path"/>: streamed to a
    /// ".part" beside it, checked, and only then renamed into place, so
    /// a half-fetched or wrong file is never what the next load finds.</summary>
    internal static async Task Fetch(HttpClient http, ModelFile file, string path, CancellationToken stop)
    {
        var part = path + ".part";
        try
        {
            await FetchTo(http, file, part, stop);
        }
        catch
        {
            File.Delete(part);
            throw;
        }
        File.Move(part, path, overwrite: true);
    }

    private static async Task FetchTo(HttpClient http, ModelFile file, string part, CancellationToken stop)
    {
        using (var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, stop))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(stop);
            await using var target = File.Create(part);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, stop)) > 0)
            {
                total += read;
                // Stopped at the size the catalogue names: a larger
                // answer is not the file, and need not fill the disk.
                if (total > file.Size)
                    throw new InvalidDataException($"{file.Name} was larger than expected");
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), stop);
            }
            if (total != file.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
                throw new InvalidDataException($"{file.Name} did not match its checksum");
        }
    }

    private static async Task<bool> Verified(string path, ModelFile file)
    {
        if (new FileInfo(path).Length != file.Size)
            return false;
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexStringLower(hash) == file.Sha256;
    }

    /// <summary>A failure in words to speak.</summary>
    private static string Speakable(Exception e) => e switch
    {
        HttpRequestException { StatusCode: { } code } => $"The model could not be downloaded: the server answered {(int)code}",
        HttpRequestException => "The model could not be downloaded: Hugging Face could not be reached",
        InvalidDataException => "The model download was damaged; it will be fetched again",
        OnnxRuntimeException => "The model did not load",
        IOException io => $"The model could not be saved: {io.Message}",
        _ => $"The model failed: {e.Message}",
    };

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
            foreach (var entry in _entries.Values)
                entry.Session?.Dispose();
    }
}
