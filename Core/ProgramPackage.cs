using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>One file in a package: its path inside the package (forward
/// slashes) and the SHA-256 of its bytes, lowercase hex. The signed
/// manifest lists every file, which is what makes the signature cover
/// the code and not just the description of it.</summary>
public sealed class ManifestFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";

    /// <summary>Uncompressed, in bytes. Informational — the hash is
    /// what verifies — but signed with the rest, so the dialog can
    /// total it truthfully.</summary>
    public long Size { get; set; }
}

/// <summary>
/// What a package says about itself: the root-level <c>manifest.json</c>
/// of an <c>.lsi</c>, extracted beside the assembly on install and read
/// from there at every launch. Written by the packer, never by hand,
/// and signed: <c>manifest.sig</c> beside it is a trusted key's
/// signature over the manifest's exact bytes.
/// </summary>
public sealed class ProgramManifest
{
    /// <summary>The stable identity: the directory name under the
    /// programs root, and what user state will key on. Lowercase, no
    /// spaces; it never changes once a program has shipped.</summary>
    public string Key { get; set; } = "";

    /// <summary>Parsed by <see cref="System.Version"/>; the directory
    /// name under the key.</summary>
    public string Version { get; set; } = "";

    /// <summary>The file name of the assembly carrying
    /// <see cref="ProgramAssemblyAttribute"/>.</summary>
    public string Assembly { get; set; } = "";

    /// <summary>What the Programs page calls it before it is loaded —
    /// the display name of its main program, or the package's own name
    /// when it carries several.</summary>
    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>Who built it, as the project file says
    /// (<c>ProgramPublisher</c>). A claim the manifest makes and the
    /// signature vouches for.</summary>
    public string Publisher { get; set; } = "";

    /// <summary>Every file in the package, with its hash. Complete: a
    /// file in the package or the installed folder that is not listed
    /// here is a refusal, because the dependency resolver would load
    /// it. Empty only in the unsigned developer layout.</summary>
    public List<ManifestFile> Files { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ProgramManifest))]
public sealed partial class ProgramManifestJsonContext : JsonSerializerContext
{
}

/// <summary>
/// The <c>.lsi</c> container and the installed layout. An <c>.lsi</c>
/// is a zip with <c>manifest.json</c> and <c>manifest.sig</c> at its
/// root and the program's files beside them — nupkg, vsix, and crx are
/// all this, and <c>System.IO.Compression</c> is in the BCL, so there is
/// nothing to invent. Installation extracts it to
/// <c>&lt;root&gt;\&lt;key&gt;\&lt;version&gt;\</c>: the version in the
/// path is load-bearing, because a loaded assembly's file is locked on
/// Windows, so a new version must land in a path nobody holds. The
/// layout is the installed-state record; there is no second file to
/// keep in step with it.
///
/// Verification is the same check at both ends. A package: the
/// signature is a trusted key's over the manifest bytes, every entry is
/// in the manifest's file table, every listed file is present, and
/// each hashes to what the table says. An installed folder: the same,
/// over the files on disk, at every launch. A failure names its reason
/// and refuses; nothing is extracted or loaded past it. The developer
/// layout (<c>programs-dev\</c>) is read with no trust and is not
/// checked — it is the build's own output, and only a Debug shell
/// scans it.
/// </summary>
public static class ProgramPackage
{
    public const string Extension = ".lsi";
    public const string ManifestFileName = "manifest.json";
    public const string SignatureFileName = "manifest.sig";

    /// <summary>Where installed programs live for this user.</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Lightspeed", "programs");

    // ── Reading ──

    /// <summary>Read and verify a package's manifest without extracting
    /// anything. Throws <see cref="InvalidDataException"/> for a
    /// package that is not one, or not a trusted one — no manifest, no
    /// signature, an untrusted key, a field missing, a version that
    /// does not parse, an entry not in the table, a listed file not in
    /// the zip. Hashes are checked at <see cref="Install"/>, as the
    /// bytes come out.</summary>
    public static ProgramManifest ReadManifest(string packagePath, PackageTrust trust)
    {
        using var archive = ZipFile.OpenRead(packagePath);
        return ReadManifest(archive, trust);
    }

    private static ProgramManifest ReadManifest(ZipArchive archive, PackageTrust trust)
    {
        var manifestBytes = ReadEntry(archive, ManifestFileName)
            ?? throw new InvalidDataException($"no {ManifestFileName} at the package root");
        var manifest = Parse(manifestBytes);
        Validate(manifest);
        var signatureBytes = ReadEntry(archive, SignatureFileName)
            ?? throw new InvalidDataException($"unsigned (no {SignatureFileName})");
        if (!trust.Verify(manifestBytes, PackageTrust.Deserialize(signatureBytes), out var reason))
            throw new InvalidDataException(reason);
        var listed = FileTable(manifest);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/'))
                continue;
            var name = NormalizePath(entry.FullName);
            if (name is ManifestFileName or SignatureFileName)
                continue;
            if (!listed.ContainsKey(name))
                throw new InvalidDataException($"{name} is not in the manifest");
        }
        foreach (var path in listed.Keys)
            if (archive.GetEntry(path) is null)
                throw new InvalidDataException($"{path} is listed but missing");
        return manifest;
    }

    private static byte[]? ReadEntry(ZipArchive archive, string name)
    {
        if (archive.GetEntry(name) is not { } entry)
            return null;
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static ProgramManifest Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, ProgramManifestJsonContext.Default.ProgramManifest)
                ?? throw new InvalidDataException($"{ManifestFileName} is empty");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{ManifestFileName} is not valid: {e.Message}");
        }
    }

    /// <summary>The manifest's own consistency, shared by the package
    /// reader and the layout scan. Throws <see cref="InvalidDataException"/>.</summary>
    public static void Validate(ProgramManifest manifest)
    {
        if (manifest.Key.Length == 0)
            throw new InvalidDataException("the manifest names no key");
        if (manifest.Key.Any(c => char.IsWhiteSpace(c) || c == '\\' || c == '/' || c == '.')
            || manifest.Key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException($"\"{manifest.Key}\" is not a valid key");
        if (!System.Version.TryParse(manifest.Version, out _))
            throw new InvalidDataException($"\"{manifest.Version}\" is not a version");
        if (manifest.Assembly.Length == 0
            || manifest.Assembly != Path.GetFileName(manifest.Assembly))
            throw new InvalidDataException("the manifest names no assembly file");
    }

    /// <summary>The file table as a lookup, validated: a signed package
    /// lists every file with a safe relative path and a hash, and
    /// names its assembly among them.</summary>
    private static Dictionary<string, string> FileTable(ProgramManifest manifest)
    {
        if (manifest.Files.Count == 0)
            throw new InvalidDataException("the manifest lists no files");
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            var path = NormalizePath(file.Path);
            if (!IsSafeRelativePath(path))
                throw new InvalidDataException($"\"{file.Path}\" is not a safe path");
            if (path is ManifestFileName or SignatureFileName)
                throw new InvalidDataException($"the manifest lists {path}, which it must not");
            if (file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException($"{path} has no hash");
            if (!table.TryAdd(path, file.Sha256.ToLowerInvariant()))
                throw new InvalidDataException($"{path} is listed twice");
        }
        if (!table.ContainsKey(manifest.Assembly))
            throw new InvalidDataException($"{manifest.Assembly} is not in the manifest");
        return table;
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    private static bool IsSafeRelativePath(string path)
    {
        if (path.Length == 0 || Path.IsPathRooted(path) || path.StartsWith('/'))
            return false;
        if (path.Contains(':'))
            return false;
        return path.Split('/').All(segment =>
            segment.Length > 0 && segment != "." && segment != ".."
            && segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    // ── Installing ──

    /// <summary>Extract a verified package into the layout, returning
    /// the version directory it now occupies. Every file is hashed as
    /// it comes out and compared to the manifest; a mismatch aborts
    /// and nothing lands. A version already present is replaced when
    /// nothing holds it; when its assembly is loaded (the file is
    /// locked), the replacement fails and the caller is told, because
    /// the answer is a higher version, not a fight with the lock.
    /// Throws <see cref="InvalidDataException"/> for a bad or untrusted
    /// package and <see cref="IOException"/> for the lock.</summary>
    public static string Install(string packagePath, string programsRoot, PackageTrust trust)
    {
        using var archive = ZipFile.OpenRead(packagePath);
        var manifest = ReadManifest(archive, trust);
        var table = FileTable(manifest);
        var target = VersionDirectory(programsRoot, manifest.Key, manifest.Version);
        // Extract beside, then move in: a half-extracted directory is
        // never what the next launch finds.
        var staging = target + ".installing";
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var name in new[] { ManifestFileName, SignatureFileName })
                File.WriteAllBytes(Path.Combine(staging, name), ReadEntry(archive, name)!);
            foreach (var (path, expected) in table)
            {
                var destination = Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var source = archive.GetEntry(path)!.Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var file = File.Create(destination))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        file.Write(buffer, 0, read);
                    }
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expected)
                    throw new InvalidDataException($"{path} does not match its manifest hash");
            }
            if (Directory.Exists(target))
                MoveAside(target);
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
        return target;
    }

    /// <summary>Where replaced versions go until the next launch
    /// sweeps them: <c>&lt;key&gt;\.stale\&lt;id&gt;\</c>. Never deleted
    /// in place, because a loaded assembly's file cannot be deleted —
    /// but it can be renamed, which is how every in-use updater works.
    /// The old generation keeps running off the renamed files until it
    /// is unloaded.</summary>
    public const string StaleDirectoryName = ".stale";

    private static void MoveAside(string target)
    {
        var stale = Path.Combine(
            Path.GetDirectoryName(target)!, StaleDirectoryName, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        try
        {
            Directory.Move(target, stale);
            return;
        }
        catch (IOException)
        {
            // Something inside is open, which blocks renaming the
            // directory but not its files.
        }
        Directory.CreateDirectory(stale);
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(stale, Path.GetRelativePath(target, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(file, destination);
        }
        Directory.Delete(target, recursive: true);
    }

    public static string VersionDirectory(string programsRoot, string key, string version) =>
        Path.Combine(programsRoot, key, version);

    // ── Packing ──

    /// <summary>Build a package from a directory: every file under it
    /// goes in, hashed into the manifest, which is then signed and
    /// written beside its signature. What the signing tool and the
    /// tests both call; the manifest's file table is filled here, not
    /// by the caller.</summary>
    public static void Pack(
        string sourceDirectory, ProgramManifest manifest, ECDsa signingKey, string outputPath)
    {
        manifest.Files = new List<ManifestFile>();
        var files = Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .ToList();
        foreach (var file in files)
        {
            var relative = NormalizePath(Path.GetRelativePath(sourceDirectory, file));
            if (relative is ManifestFileName or SignatureFileName)
                continue;
            using var stream = File.OpenRead(file);
            manifest.Files.Add(new ManifestFile
            {
                Path = relative,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(stream)),
                Size = stream.Length,
            });
        }
        Validate(manifest);
        FileTable(manifest);
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(
            manifest, ProgramManifestJsonContext.Default.ProgramManifest);
        var signature = PackageTrust.Serialize(PackageTrust.Sign(signingKey, manifestBytes));

        if (File.Exists(outputPath))
            File.Delete(outputPath);
        using var archive = ZipFile.Open(outputPath, ZipArchiveMode.Create);
        WriteEntry(archive, ManifestFileName, manifestBytes);
        WriteEntry(archive, SignatureFileName, signature);
        foreach (var file in manifest.Files)
            archive.CreateEntryFromFile(
                Path.Combine(sourceDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar)),
                file.Path);
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    // ── The layout ──

    /// <summary>One installed program: a version present under its
    /// key, with the manifest that version carries.</summary>
    public sealed record Installed(
        string Key, Version Version, string Directory, ProgramManifest Manifest)
    {
        public string AssemblyPath => Path.Combine(Directory, Manifest.Assembly);
    }

    /// <summary>Walk one root: every key directory, every parseable
    /// version under it, highest first within a key — the loader takes
    /// the first that loads, so a broken update falls back to the
    /// version before it. With trust, every version is verified as a
    /// package is (signature, table, hashes, no strays); with null,
    /// nothing is checked — the developer layout. Directories that are
    /// not a version, or fail verification, are reported rather than
    /// skipped, so a damaged install is heard. A root that does not
    /// exist is simply empty — the recovery position.</summary>
    public static (IReadOnlyList<Installed> Installed, IReadOnlyList<ProgramRefusal> Refused)
        Scan(string programsRoot, PackageTrust? trust)
    {
        var installed = new List<Installed>();
        var refused = new List<ProgramRefusal>();
        if (!Directory.Exists(programsRoot))
            return (installed, refused);
        foreach (var keyDirectory in Directory.EnumerateDirectories(programsRoot).Order())
        {
            var key = Path.GetFileName(keyDirectory);
            var versions = new List<Installed>();
            foreach (var versionDirectory in Directory.EnumerateDirectories(keyDirectory))
            {
                var name = Path.GetFileName(versionDirectory);
                // Staging and the stale bin are the installer's, not
                // versions.
                if (name.EndsWith(".installing", StringComparison.Ordinal) || name.StartsWith('.'))
                    continue;
                if (!System.Version.TryParse(name, out var version))
                {
                    refused.Add(new ProgramRefusal(key, name, "the version directory is not a version"));
                    continue;
                }
                ProgramManifest manifest;
                try
                {
                    manifest = ReadInstalledManifest(versionDirectory, trust);
                }
                catch (Exception e) when (e is IOException or InvalidDataException
                    or JsonException or UnauthorizedAccessException)
                {
                    refused.Add(new ProgramRefusal(key, name, e.Message));
                    continue;
                }
                versions.Add(new Installed(key, version, versionDirectory, manifest));
            }
            installed.AddRange(versions.OrderByDescending(v => v.Version));
        }
        return (installed, refused);
    }

    private static ProgramManifest ReadInstalledManifest(string versionDirectory, PackageTrust? trust)
    {
        var manifestPath = Path.Combine(versionDirectory, ManifestFileName);
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"no {ManifestFileName}");
        var manifestBytes = File.ReadAllBytes(manifestPath);
        var manifest = Parse(manifestBytes);
        Validate(manifest);
        if (trust is null)
        {
            if (!File.Exists(Path.Combine(versionDirectory, manifest.Assembly)))
                throw new FileNotFoundException($"{manifest.Assembly} is missing");
            return manifest;
        }
        var signaturePath = Path.Combine(versionDirectory, SignatureFileName);
        if (!File.Exists(signaturePath))
            throw new InvalidDataException($"unsigned (no {SignatureFileName})");
        if (!trust.Verify(manifestBytes, PackageTrust.Deserialize(File.ReadAllBytes(signaturePath)),
                out var reason))
            throw new InvalidDataException(reason);
        var table = FileTable(manifest);
        foreach (var (path, expected) in table)
        {
            var file = Path.Combine(versionDirectory, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file))
                throw new InvalidDataException($"{path} is listed but missing");
            using var stream = File.OpenRead(file);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != expected)
                throw new InvalidDataException($"{path} does not match its manifest hash");
        }
        foreach (var file in Directory.EnumerateFiles(versionDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = NormalizePath(Path.GetRelativePath(versionDirectory, file));
            if (relative is ManifestFileName or SignatureFileName)
                continue;
            if (!table.ContainsKey(relative))
                throw new InvalidDataException($"{relative} is not in the manifest");
        }
        return manifest;
    }

    /// <summary>Delete every version directory under a root except the
    /// ones named (<c>ProgramLoader.VersionsToKeep</c> decides: the
    /// loaded version, its rollback, and anything newer) and anything
    /// that is not a version directory. Runs after loading, so nothing
    /// it deletes is locked; a directory that refuses to go is left
    /// for next time. Returns what it removed.</summary>
    public static IReadOnlyList<string> Sweep(
        string programsRoot, IEnumerable<(string Key, Version Version)> keep)
    {
        var removed = new List<string>();
        if (!Directory.Exists(programsRoot))
            return removed;
        var kept = keep.Select(k => VersionDirectory(programsRoot, k.Key, k.Version.ToString()))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var keyDirectory in Directory.EnumerateDirectories(programsRoot))
            foreach (var versionDirectory in Directory.EnumerateDirectories(keyDirectory))
            {
                if (kept.Contains(versionDirectory))
                    continue;
                var name = Path.GetFileName(versionDirectory);
                // Versions below the rollback, and whatever a replace
                // moved aside (nothing holds it now; the last launch's
                // contexts are gone with the process).
                if (!System.Version.TryParse(name, out _) && name != StaleDirectoryName)
                    continue;
                try
                {
                    Directory.Delete(versionDirectory, recursive: true);
                    removed.Add(versionDirectory);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        return removed;
    }
}
