using System.Numerics;
using TP3.Security.Mnemonic.Core;

namespace TP3.Security.Mnemonic.Codec;

internal static class MnemonicDecoder
{
    public static (Seed Seed, DateTime CreationTime) DecodePlaintext(string[] words)
    {
        if (words.Length != Constants.PlaintextPhraseBitCount / Wordlist4096.BitsPerWord)
        {
            throw new ArgumentException($"Plaintext phrases must contain exactly {Constants.PlaintextPhraseBitCount / Wordlist4096.BitsPerWord} words", nameof(words));
        }

        var payload = DecodeWordsToPayload(words, Constants.PlaintextPhraseBitCount);
        return ParsePlaintextPayload(payload);
    }

    private static BigInteger DecodeWordsToPayload(string[] words, uint expectedBitCount)
    {
        var indices = new ushort[words.Length];
        for (int i = 0; i < words.Length; i++)
        {
            indices[i] = Wordlist4096.GetWordIndex(words[i]);
        }

        return DecodeIndicesToPayload(indices, expectedBitCount);
    }

    private static BigInteger DecodeIndicesToPayload(ushort[] indices, uint expectedBitCount)
    {
        if (expectedBitCount % Wordlist4096.BitsPerWord != 0)
        {
            throw new ArgumentException($"Bit count must be divisible by {Wordlist4096.BitsPerWord}", nameof(expectedBitCount));
        }

        var expectedWordCount = (int)(expectedBitCount / Wordlist4096.BitsPerWord);
        if (indices.Length != expectedWordCount)
        {
            throw new ArgumentException($"Expected {expectedWordCount} words, got {indices.Length}", nameof(indices));
        }

        // Reconstruct payload from left to right (most significant bits first)
        var payload = BigInteger.Zero;
        foreach (var index in indices)
        {
            payload = (payload << Wordlist4096.BitsPerWord) | index;
        }

        return payload;
    }

    private static (Seed Seed, DateTime CreationTime) ParsePlaintextPayload(BigInteger payload)
    {
        var bitBuffer = new BitBuffer(payload, (int)Constants.PlaintextPhraseBitCount);

        // Extract checksum (5 bits from right)
        var checksum = bitBuffer.ExtractTrailingBits(Constants.ChecksumBitCount);

        // Extract creation offset (31 bits)
        var creationOffset = bitBuffer.ExtractTrailingBits(Constants.CreationOffsetBitCount);

        // Extract entropy (128 bits)
        var entropyBigInt = bitBuffer.ExtractTrailingBits(Constants.EntropyBitCount);

        // Extract version (4 bits)
        var version = bitBuffer.ExtractTrailingBits(Constants.MnemonicVersionBitCount);

        // Verify version
        if (version != 0)
        {
            throw new ArgumentException($"Expected plaintext version 0, got {version}");
        }

        // Verify checksum
        var payloadForChecksum = CreatePlaintextPayloadForChecksum(entropyBigInt, (uint)creationOffset);
        var expectedChecksum = ChecksumService.ComputeCrc32(payloadForChecksum) & Constants.ChecksumMask;
        if (checksum != expectedChecksum)
        {
            throw new InvalidDataException($"Checksum mismatch: expected 0x{expectedChecksum:X}, got 0x{checksum:X}");
        }

        // Convert to seed and creation time
        var seed = Seed.FromBigInteger(entropyBigInt);
        var creationTime = Constants.EpochStart.AddSeconds((double)creationOffset);

        return (seed, creationTime);
    }

    private static byte[] CreatePlaintextPayloadForChecksum(BigInteger entropy, uint creationOffset)
    {
        var bitBuffer = new BitBuffer();
        bitBuffer.AppendTrailingBits(0, Constants.MnemonicVersionBitCount); // Version 0
        bitBuffer.AppendTrailingBits(entropy, Constants.EntropyBitCount);
        bitBuffer.AppendTrailingBits(creationOffset, Constants.CreationOffsetBitCount);
        return bitBuffer.ToByteArray();
    }

}