// The packer and signer. See Pack.csproj.
//
//   Pack keygen [name]
//       Create a signing key in Windows key storage, non-exportable,
//       and print the line to add to PackageTrust.CalmComputersKeys.
//       Fails if the key exists; delete it through certmgr or `certutil
//       -delkey` if it must be replaced.
//   Pack show [name]
//       Print the public key and id of the existing key.
//   Pack pack <publishDir> <key> <version> <assembly> <name> <description> <publisher> <output> [keyName]
//       Hash the directory into a manifest, sign it, write the .lsi.
//   Pack index <programs.json> <package>...
//       List the packages in the index Lightspeed gets programs from,
//       each replacing its program's line. build/publish.ps1 calls it.

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Lightspeed.Core;

// Windows key storage is the whole point; the tool is not for elsewhere.
[assembly: SupportedOSPlatform("windows")]

const string DefaultKeyName = "Lightspeed Signing";

try
{
    return args switch
    {
        ["keygen", ..] => Keygen(args.Length > 1 ? args[1] : DefaultKeyName),
        ["show", ..] => Show(args.Length > 1 ? args[1] : DefaultKeyName),
        ["pack", var dir, var key, var version, var assembly, var name, var description, var publisher, var output]
            => Pack(dir, key, version, assembly, name, description, publisher, output, DefaultKeyName),
        ["pack", var dir, var key, var version, var assembly, var name, var description, var publisher, var output, var keyName]
            => Pack(dir, key, version, assembly, name, description, publisher, output, keyName),
        ["index", var index, _, ..] => Index(index, args[2..]),
        _ => Usage(),
    };
}
catch (Exception e) when (e is CryptographicException or IOException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine($"Pack: {e.Message}");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine(
        "usage: Pack keygen [name] | Pack show [name] | Pack pack <publishDir> <key> <version> <assembly> <name> <description> <publisher> <output> [keyName] | Pack index <programs.json> <package>...");
    return 2;
}

// Everything is checked before the index is written, so a package that
// is refused leaves it as it was.
static int Index(string indexPath, string[] packages)
{
    var programs = File.Exists(indexPath)
        ? JsonSerializer.Deserialize(File.ReadAllText(indexPath), FeedJsonContext.Default.ListFeedProgram) ?? new()
        : new List<FeedProgram>();
    foreach (var package in packages)
    {
        // The shell's own check, so what it would refuse is never listed.
        var manifest = ProgramPackage.ReadManifest(package, PackageTrust.Default);
        var file = Path.GetFileName(package);
        if (file != $"{manifest.Key}-{manifest.Version}{ProgramPackage.Extension}")
            throw new InvalidDataException($"{file} holds {manifest.Key} {manifest.Version}; its name must say so");
        var listed = programs.Find(p => p.Key == manifest.Key);
        if (listed is not null && ProgramInstaller.CompareVersions(manifest.Version, listed.Version) < 0)
            throw new InvalidDataException($"{file} is older than the published {listed.Version}");
        programs.RemoveAll(p => p.Key == manifest.Key);
        using var bytes = File.OpenRead(package);
        programs.Add(new FeedProgram(
            manifest.Key, manifest.Name, manifest.Description, manifest.Publisher, manifest.Version,
            bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), ProgramFeedClient.ReleaseUrl + file));
    }
    programs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
    File.WriteAllText(indexPath, JsonSerializer.Serialize(programs, FeedJsonContext.Default.ListFeedProgram));
    return 0;
}

static int Keygen(string keyName)
{
    if (CngKey.Exists(keyName))
    {
        Console.Error.WriteLine($"Pack: a key named \"{keyName}\" already exists; `Pack show` prints it.");
        return 1;
    }
    // Non-exportable: the private half never leaves Windows key
    // storage. Signing asks the OS; nothing can copy the key out.
    using var key = CngKey.Create(CngAlgorithm.ECDsaP256, keyName, new CngKeyCreationParameters
    {
        ExportPolicy = CngExportPolicies.None,
        KeyUsage = CngKeyUsages.Signing,
        KeyCreationOptions = CngKeyCreationOptions.None,
    });
    using var ecdsa = new ECDsaCng(key);
    Print(ecdsa, keyName);
    Console.WriteLine();
    Console.WriteLine("Add the base64 line to PackageTrust.CalmComputersKeys in Core/PackageSigning.cs.");
    return 0;
}

static int Show(string keyName)
{
    if (!CngKey.Exists(keyName))
    {
        Console.Error.WriteLine($"Pack: no key named \"{keyName}\"; run `Pack keygen` first.");
        return 1;
    }
    using var ecdsa = new ECDsaCng(CngKey.Open(keyName));
    Print(ecdsa, keyName);
    return 0;
}

static void Print(ECDsa ecdsa, string keyName)
{
    var spki = ecdsa.ExportSubjectPublicKeyInfo();
    Console.WriteLine($"Key: {keyName}");
    Console.WriteLine($"Id:  {PackageTrust.KeyId(spki)}");
    Console.WriteLine(Convert.ToBase64String(spki));
}

static int Pack(
    string publishDir, string key, string version, string assembly, string name,
    string description, string publisher, string output, string keyName)
{
    if (!CngKey.Exists(keyName))
    {
        Console.Error.WriteLine(
            $"Pack: no signing key named \"{keyName}\" on this machine; run `Pack keygen` first. Nothing was packed.");
        return 1;
    }
    using var ecdsa = new ECDsaCng(CngKey.Open(keyName));
    var manifest = new ProgramManifest
    {
        Key = key,
        Version = version,
        Assembly = assembly,
        Name = name,
        Description = description,
        Publisher = publisher,
    };
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
    ProgramPackage.Pack(publishDir, manifest, ecdsa, output);
    Console.WriteLine($"Packed {output} ({manifest.Files.Count} files, key {PackageTrust.KeyId(ecdsa.ExportSubjectPublicKeyInfo())})");
    return 0;
}
