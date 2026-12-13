using System.Numerics;
using System.Runtime.InteropServices;

namespace EraseStand.Core;

/// <summary>
/// 書き込みパターン。乱数はシードとチャンク番号から決まる（xoshiro256**）ので、
/// 検証時にシードから同じバイト列を作り直して突き合わせられる。
/// </summary>
public static class Pattern
{
    public static void FillRandom(Span<byte> buf, ulong seed, long chunkIndex)
    {
        ulong sm = seed ^ (0x9E3779B97F4A7C15UL * (ulong)(chunkIndex + 1));
        ulong s0 = SplitMix(ref sm), s1 = SplitMix(ref sm), s2 = SplitMix(ref sm), s3 = SplitMix(ref sm);
        var u = MemoryMarshal.Cast<byte, ulong>(buf);
        for (int i = 0; i < u.Length; i++)
        {
            ulong result = BitOperations.RotateLeft(s1 * 5, 7) * 9;
            ulong t = s1 << 17;
            s2 ^= s0;
            s3 ^= s1;
            s1 ^= s2;
            s0 ^= s3;
            s2 ^= t;
            s3 = BitOperations.RotateLeft(s3, 45);
            u[i] = result;
        }
    }

    /// <summary>10% 抜き取り検証の対象チャンクか。先頭と末尾は必ず含める。</summary>
    public static bool IsSampled(ulong seed, long index, long lastIndex)
    {
        if (index == 0 || index == lastIndex) return true;
        ulong x = seed ^ ((ulong)index * 0xD6E8FEB86659FD93UL);
        return SplitMix(ref x) % 10 == 0;
    }

    static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
