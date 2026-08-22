using System.Security.Cryptography;
using Lightspeed.Core;

namespace Lightspeed.Tests;

/// <summary>The suite's signing key: ephemeral, generated once per
/// run, trusted by the services the tests build. The real key lives in
/// Windows key storage on the signing machines and is never touched
/// here.</summary>
internal static class TestSigning
{
    public static ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>A second key nobody trusts, for the untrusted-signer
    /// cases.</summary>
    public static ECDsa StrangerKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static PackageTrust Trust { get; } =
        PackageTrust.FromPublicKeys(Key.ExportSubjectPublicKeyInfo());

    /// <summary>Pack one assembly (plus any extra files) into a signed
    /// package at <paramref name="outputPath"/>.</summary>
    public static ProgramManifest Pack(
        string outputPath, string assemblyPath, string key, string version, string name,
        ECDsa? signingKey = null, IReadOnlyDictionary<string, byte[]>? extraFiles = null)
    {
        var staging = Path.Combine(
            Path.GetTempPath(), "lightspeed-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            File.Copy(assemblyPath, Path.Combine(staging, Path.GetFileName(assemblyPath)));
            if (extraFiles is not null)
                foreach (var (path, bytes) in extraFiles)
                {
                    var target = Path.Combine(staging, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, bytes);
                }
            var manifest = new ProgramManifest
            {
                Key = key, Version = version, Assembly = Path.GetFileName(assemblyPath), Name = name,
                Publisher = "CalmComputers",
            };
            ProgramPackage.Pack(staging, manifest, signingKey ?? Key, outputPath);
            return manifest;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>Pack and install into a root, the way a user's install
    /// lands: signed, verified, extracted. Returns the version directory.</summary>
    public static string Place(
        string root, string key, string version, string assemblyPath, string name)
    {
        var package = Path.Combine(
            Path.GetTempPath(), "lightspeed-pack-" + Guid.NewGuid().ToString("N") + ProgramPackage.Extension);
        try
        {
            Pack(package, assemblyPath, key, version, name);
            return ProgramPackage.Install(package, root, Trust);
        }
        finally
        {
            File.Delete(package);
        }
    }
}
