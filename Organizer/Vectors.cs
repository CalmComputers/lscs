using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Lightspeed.Organizer;

/// <summary>
/// Vectors as bytes: each is quantized symmetrically with a scale of
/// its own,
///
///     scale = max |v_i| / 127
///     q_i   = round(v_i / scale)
///
/// so a cosine of two normalized vectors is
///
///     cos(a, b) ~ scale_a * scale_b * sum of qa_i * qb_i
///
/// with the sum an integer dot product. A quarter of the memory of
/// floats, and the ranking order barely moves (the knowledge base's
/// projects/organizer.md, section 5).
/// </summary>
public static class Vectors
{
    public static (sbyte[] Values, float Scale) Quantize(ReadOnlySpan<float> v)
    {
        var max = 0f;
        foreach (var x in v)
            max = Math.Max(max, Math.Abs(x));
        var q = new sbyte[v.Length];
        if (max == 0)
            return (q, 0);
        var scale = max / 127f;
        for (var i = 0; i < v.Length; i++)
            q[i] = (sbyte)Math.Clamp((int)MathF.Round(v[i] / scale), -127, 127);
        return (q, scale);
    }

    public static float Cosine(sbyte[] a, float scaleA, sbyte[] b, float scaleB) =>
        a.Length != b.Length ? 0 : scaleA * scaleB * Dot(a, b);

    /// <summary>The integer dot product, sixteen lanes at a time where
    /// the processor has them. With AVX2, each sixteen bytes are widened
    /// to shorts as they load and multiplied pairwise into ints by one
    /// instruction (vpmaddwd); the products never overflow, since each is
    /// at most 127 squared.</summary>
    public static int Dot(ReadOnlySpan<sbyte> a, ReadOnlySpan<sbyte> b)
    {
        // The loads below read b as far as a goes, unchecked.
        if (a.Length != b.Length)
            throw new ArgumentException("Vectors of different lengths");
        var sum = 0;
        var i = 0;
        if (Avx2.IsSupported && a.Length >= 16)
        {
            var acc = Vector256<int>.Zero;
            ref var ra = ref MemoryMarshal.GetReference(a);
            ref var rb = ref MemoryMarshal.GetReference(b);
            for (; i + 16 <= a.Length; i += 16)
            {
                var va = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref ra, (nuint)i));
                var vb = Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref rb, (nuint)i));
                acc = Avx2.Add(acc, Avx2.MultiplyAddAdjacent(va, vb));
            }
            sum = Vector256.Sum(acc);
        }
        else if (Vector256.IsHardwareAccelerated && a.Length >= 16)
        {
            var acc = Vector256<int>.Zero;
            for (; i + 16 <= a.Length; i += 16)
            {
                var va = Vector256.WidenLower(Vector128.Create(a.Slice(i, 16)).ToVector256());
                var vb = Vector256.WidenLower(Vector128.Create(b.Slice(i, 16)).ToVector256());
                var products = va * vb;
                acc += Vector256.WidenLower(products) + Vector256.WidenUpper(products);
            }
            sum = Vector256.Sum(acc);
        }
        for (; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }
}
