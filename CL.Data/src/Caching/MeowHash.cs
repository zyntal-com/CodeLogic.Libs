/* ========================================================================

   Meow - A Fast Non-cryptographic Hash
   (C) Copyright 2018-2019 by Molly Rocket, Inc. (https://mollyrocket.com)
   
   See https://mollyrocket.com/meowhash for details.
   
   ========================================================================
   
   zlib License
   
   (C) Copyright 2018-2019 Molly Rocket, Inc.
   
   This software is provided 'as-is', without any express or implied
   warranty.  In no event will the authors be held liable for any damages
   arising from the use of this software.
   
   Permission is granted to anyone to use this software for any purpose,
   including commercial applications, and to alter it and redistribute it
   freely, subject to the following restrictions:
   
   1. The origin of this software must not be misrepresented; you must not
      claim that you wrote the original software. If you use this software
      in a product, an acknowledgment in the product documentation would be
      appreciated but is not required.
   2. Altered source versions must be plainly marked as such, and must not be
      misrepresented as being the original software.
   3. This notice may not be removed or altered from any source distribution.
   
   ========================================================================
*/
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CL.Data.Caching;

// Managed adaptation of Molly Rocket's Meow Hash 0.5/calico, one-shot default-seed variant.
// Reference revision b080caa7e51576fe3151c8976110df7966fa6a38.
internal static class MeowHash
{
    internal static bool IsSupported => X86Base.X64.IsSupported && Aes.IsSupported && Ssse3.IsSupported;

    private static ReadOnlySpan<byte> Seed => [
        0x32, 0x43, 0xF6, 0xA8, 0x88, 0x5A, 0x30, 0x8D,
        0x31, 0x31, 0x98, 0xA2, 0xE0, 0x37, 0x07, 0x34,
        0x4A, 0x40, 0x93, 0x82, 0x22, 0x99, 0xF3, 0x1D,
        0x00, 0x82, 0xEF, 0xA9, 0x8E, 0xC4, 0xE6, 0xC8,
        0x94, 0x52, 0x82, 0x1E, 0x63, 0x8D, 0x01, 0x37,
        0x7B, 0xE5, 0x46, 0x6C, 0xF3, 0x4E, 0x90, 0xC6,
        0xCC, 0x0A, 0xC2, 0x9B, 0x7C, 0x97, 0xC5, 0x0D,
        0xD3, 0xF8, 0x4D, 0x5B, 0x5B, 0x54, 0x70, 0x91,
        0x79, 0x21, 0x6D, 0x5D, 0x98, 0x97, 0x9F, 0xB1,
        0xBD, 0x13, 0x10, 0xBA, 0x69, 0x8D, 0xFB, 0x5A,
        0xC2, 0xFF, 0xD7, 0x2D, 0xBD, 0x01, 0xAD, 0xFB,
        0x7B, 0x8E, 0x1A, 0xFE, 0xD6, 0xA2, 0x67, 0xE9,
        0x6B, 0xA7, 0xC9, 0x04, 0x5F, 0x12, 0xC7, 0xF9,
        0x92, 0x4A, 0x19, 0x94, 0x7B, 0x39, 0x16, 0xCF,
        0x70, 0x80, 0x1F, 0x2E, 0x28, 0x58, 0xEF, 0xC1,
        0x66, 0x36, 0x92, 0x0D, 0x87, 0x15, 0x74, 0xE6
    ];

    internal static UInt128 Hash(ReadOnlySpan<byte> data)
    {
        Span<Vector128<byte>> lanes = stackalloc Vector128<byte>[8];
        MemoryMarshal.Cast<byte, Vector128<byte>>(Seed).CopyTo(lanes);
        int offset = 0;
        while (data.Length - offset >= 256)
        {
            for (int i = 0; i < 8; i++, offset += 32)
                MixBlock(lanes, i, data[offset..]);
        }

        Span<byte> tail = stackalloc byte[32];
        tail.Clear();
        data[(data.Length & ~31)..].CopyTo(tail);
        MixSuffix(lanes, 0, Load(tail), Load(tail[16..]));
        MixSuffix(lanes, 1, Vector128<byte>.Zero, Vector128.CreateScalar((ulong)data.Length).AsByte());
        for (int i = 2; data.Length - offset >= 32; i++, offset += 32)
            MixBlock(lanes, i & 7, data[offset..]);

        for (int i = 0; i < 12; i++)
        {
            ref var a = ref lanes[i & 7];
            ref var b = ref lanes[(i + 1) & 7];
            ref var d = ref lanes[(i + 4) & 7];
            ref var e = ref lanes[(i + 5) & 7];
            var f = lanes[(i + 6) & 7];
            a = Aes.Decrypt(a, d);
            b = Add(b, e);
            d ^= f;
            d = Aes.Decrypt(d, b);
            e = Add(e, f);
            b ^= lanes[(i + 2) & 7];
        }
        var result = Add(Add(lanes[0], lanes[2]) ^ Add(lanes[1], lanes[3]),
                         Add(lanes[4], lanes[6]) ^ Add(lanes[5], lanes[7])).AsUInt64();
        return new UInt128(result.GetElement(1), result.GetElement(0));
    }

    private static Vector128<byte> Load(ReadOnlySpan<byte> bytes) => MemoryMarshal.Read<Vector128<byte>>(bytes);
    private static Vector128<byte> Add(Vector128<byte> x, Vector128<byte> y) => (x.AsUInt64() + y.AsUInt64()).AsByte();

    private static void MixBlock(Span<Vector128<byte>> lanes, int i, ReadOnlySpan<byte> block) =>
        Mix(lanes, i, Load(block[15..]), Load(block), Load(block[1..]), Load(block[16..]));

    private static void MixSuffix(Span<Vector128<byte>> lanes, int i, Vector128<byte> low, Vector128<byte> high) =>
        Mix(lanes, i, Ssse3.AlignRight(low, high, 15), low, Ssse3.AlignRight(low, high, 1), high);

    private static void Mix(Span<Vector128<byte>> lanes, int i, Vector128<byte> a, Vector128<byte> b,
        Vector128<byte> c, Vector128<byte> d)
    {
        ref var second = ref lanes[(i + 4) & 7];
        ref var fourth = ref lanes[(i + 1) & 7];
        lanes[i] = Aes.Decrypt(lanes[i], second);
        lanes[(i + 6) & 7] = Add(lanes[(i + 6) & 7], a);
        second = Aes.Decrypt(second ^ b, fourth);
        lanes[(i + 2) & 7] = Add(lanes[(i + 2) & 7], c);
        fourth ^= d;
    }
}
