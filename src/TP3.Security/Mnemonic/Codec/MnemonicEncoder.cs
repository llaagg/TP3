using System.Numerics;
using TP3.Security.Mnemonic.Core;

namespace TP3.Security.Mnemonic.Codec;

internal static class MnemonicEncoder
{
    public static string[] EncodeToPlaintext(Seed seed, DateTime creationTime)
    {
        var payload = CreatePlaintextPayload(seed, creationTime);
        return EncodePayload(payload, Constants.PlaintextPhraseBitCount);
    }

    private static BigInteger CreatePlaintextPayload(Seed seed, DateTime creationTime)
    {
        var bitBuffer = new BitBuffer();

        // Version (4 bits) - Version 0 for plaintext
        bitBuffer.AppendTrailingBits(0, Constants.MnemonicVersionBitCount);

        // Entropy (128 bits)
        var seedBigInt = seed.ToBigInteger();
        bitBuffer.AppendTrailingBits(seedBigInt, Constants.EntropyBitCount);

        // Creation offset (31 bits)
        var creationOffset = GetCreationOffset(creationTime);
        bitBuffer.AppendTrailingBits(creationOffset, Constants.CreationOffsetBitCount);

        // Calculate checksum (5 bits)
        var payloadBytes = bitBuffer.ToByteArray();
        var checksum = ChecksumService.ComputeCrc32(payloadBytes) & Constants.ChecksumMask;
        bitBuffer.AppendTrailingBits(checksum, Constants.ChecksumBitCount);

        return bitBuffer.ToBigInteger();
    }

    private static string[] EncodePayload(BigInteger payload, uint bitCount)
    {
        var indices = EncodeToIndices(payload, bitCount);
        var words = new string[indices.Length];
        
        for (int i = 0; i < indices.Length; i++)
        {
            words[i] = Wordlist4096.GetWord(indices[i]);
        }
        
        return words;
    }

    private static ushort[] EncodeToIndices(BigInteger payload, uint bitCount)
    {
        if (bitCount % Wordlist4096.BitsPerWord != 0)
        {
            throw new ArgumentException($"Bit count must be divisible by {Wordlist4096.BitsPerWord}", nameof(bitCount));
        }

        var wordCount = (int)(bitCount / Wordlist4096.BitsPerWord);
        var indices = new ushort[wordCount];
        var remainingPayload = payload;

        // Extract words from right to left (least significant bits first)
        for (int i = wordCount - 1; i >= 0; i--)
        {
            var wordIndex = remainingPayload & ((1 << Wordlist4096.BitsPerWord) - 1);
            indices[i] = (ushort)wordIndex;
            remainingPayload >>= Wordlist4096.BitsPerWord;
        }

        return indices;
    }

    private static uint GetCreationOffset(DateTime creationTime)
    {
        var epoch = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var offset = (long)(creationTime - epoch).TotalSeconds;
        
        if (offset < 0)
        {
            throw new ArgumentException("Creation time cannot be before 2023-01-01", nameof(creationTime));
        }
        
        if (offset > (1L << (int)Constants.CreationOffsetBitCount) - 1)
        {
            throw new ArgumentException("Creation time is too far in the future", nameof(creationTime));
        }

        return (uint)offset;
    }

}