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

using System.Runtime.Versioning;
using System.Security.Cryptography;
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
        _ => Usage(),
    };
}
catch (Exception e) when (e is CryptographicException or IOException or InvalidDataException)
{
    Console.Error.WriteLine($"Pack: {e.Message}");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine(
        "usage: Pack keygen [name] | Pack show [name] | Pack pack <publishDir> <key> <version> <assembly> <name> <description> <publisher> <output> [keyName]");
    return 2;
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
