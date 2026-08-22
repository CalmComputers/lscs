using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>The detached signature beside a manifest: <c>manifest.sig</c>.
/// Names the algorithm and the signing key so a verifier looks the
/// key up rather than trying every one, and so another algorithm (a
/// hardware-backed key) can join the trusted list later without the
/// format changing.</summary>
public sealed class PackageSignature
{
    public string Algorithm { get; set; } = "";

    /// <summary>See <see cref="PackageTrust.KeyId"/>.</summary>
    public string KeyId { get; set; } = "";

    /// <summary>Base64 of the signature bytes, in the fixed-width
    /// (IEEE P1363) form - no DER, so no encoding ambiguity.</summary>
    public string Signature { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PackageSignature))]
public sealed partial class PackageSignatureJsonContext : JsonSerializerContext
{
}

/// <summary>
/// The public keys a shell accepts packages from. A package is
/// CalmComputers' because its manifest is signed by one of these; the
/// private halves live in Windows key storage on the signing
/// machines, non-exportable, and never in this repository. Rotation
/// is adding a key here and shipping a shell; revocation is the
/// reverse. Tests build their own trust over an ephemeral key, so the
/// suite never touches a real one.
/// </summary>
public sealed class PackageTrust
{
    /// <summary>ECDSA over NIST P-256 with SHA-256: in the BCL, and the
    /// one algorithm Windows key storage can hold non-exportably.</summary>
    public const string EcdsaP256Sha256 = "ecdsa-p256-sha256";

    /// <summary>CalmComputers' signing keys, as base64
    /// SubjectPublicKeyInfo. Add the line <c>Pack keygen</c> prints.</summary>
    public static readonly string[] CalmComputersKeys =
    {
        // fbf2eef1ccc13f44, workstation key
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEpkVKAL+rmLrXaE+l0UVzAwrOt5vuQ4iSzSj+jouej1pfWMs9nYpZSponP3xD3lV2BWppojQatnQw2J3m2JJLNw==",
        // 21cf4e9dbb325664, laptop key
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEMTXHKscvRKgEyaeHWWtelNRnr/gfsJDYQeqAsKoeqbCyry0gnOvNQc0xtDLNryG11O7oZ80xkHBil4Qv2ojtgQ==",
};

    /// <summary>The shell's trust: CalmComputers' keys.</summary>
    public static PackageTrust Default { get; } = FromPublicKeys(
        CalmComputersKeys.Select(Convert.FromBase64String).ToArray());

    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);

    private PackageTrust()
    {
    }

    /// <summary>Trust exactly these keys (SubjectPublicKeyInfo DER).</summary>
    public static PackageTrust FromPublicKeys(params byte[][] publicKeys)
    {
        var trust = new PackageTrust();
        foreach (var key in publicKeys)
        {
            using var check = ECDsa.Create();
            check.ImportSubjectPublicKeyInfo(key, out _);
            trust._keys[KeyId(key)] = key;
        }
        return trust;
    }

    public IReadOnlyCollection<string> KeyIds => _keys.Keys;

    /// <summary>A key's short name: the first sixteen hex digits of the
    /// SHA-256 of its SubjectPublicKeyInfo. Carried in every signature
    /// and printed by keygen, so a refusal can name the key it did not
    /// recognise.</summary>
    public static string KeyId(byte[] subjectPublicKeyInfo) =>
        Convert.ToHexStringLower(SHA256.HashData(subjectPublicKeyInfo))[..16];

    /// <summary>Whether the signature is a trusted key's signature over
    /// exactly these bytes. The reason, when not, is in the words a
    /// refusal speaks.</summary>
    public bool Verify(ReadOnlySpan<byte> manifestBytes, PackageSignature signature, out string reason)
    {
        if (signature.Algorithm != EcdsaP256Sha256)
        {
            reason = $"signed with an unknown algorithm ({signature.Algorithm})";
            return false;
        }
        if (!_keys.TryGetValue(signature.KeyId, out var key))
        {
            reason = $"signed by an untrusted key ({signature.KeyId})";
            return false;
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(signature.Signature);
        }
        catch (FormatException)
        {
            reason = "the signature is not readable";
            return false;
        }
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(key, out _);
        if (!ecdsa.VerifyData(
                manifestBytes, bytes, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            reason = "the signature does not match the manifest";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>Sign manifest bytes with a private key - the packer's
    /// half. The key is whatever <see cref="ECDsa"/> the caller holds:
    /// an ephemeral one in tests, a Windows key-storage handle in the
    /// signing tool.</summary>
    public static PackageSignature Sign(ECDsa privateKey, ReadOnlySpan<byte> manifestBytes)
    {
        var signature = privateKey.SignData(
            manifestBytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new PackageSignature
        {
            Algorithm = EcdsaP256Sha256,
            KeyId = KeyId(privateKey.ExportSubjectPublicKeyInfo()),
            Signature = Convert.ToBase64String(signature),
        };
    }

    public static byte[] Serialize(PackageSignature signature) =>
        JsonSerializer.SerializeToUtf8Bytes(
            signature, PackageSignatureJsonContext.Default.PackageSignature);

    /// <summary>Throws <see cref="InvalidDataException"/> for bytes
    /// that are not a signature file.</summary>
    public static PackageSignature Deserialize(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize(
                    bytes, PackageSignatureJsonContext.Default.PackageSignature)
                ?? throw new InvalidDataException("the signature file is empty");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"the signature file is not valid: {e.Message}");
        }
    }
}
