using System.Security.Cryptography;
using Org.BouncyCastle.Security;

namespace TP3.Security;

public static partial class PgpCrypt
{
    private class DeterministicRandom : SecureRandom
    {
        private readonly SHA256 sha256 = SHA256.Create();
        private byte[] state;
        private int counter;
        
        public DeterministicRandom(byte[] seed)
        {
            state = (byte[])seed.Clone();
            counter = 0;
        }
        
        public override void NextBytes(byte[] buffer) => Fill(buffer.AsSpan());

        public override void NextBytes(byte[] buffer, int start, int length) => Fill(buffer.AsSpan(start, length));

        public override void NextBytes(Span<byte> buffer) => Fill(buffer);

        public override int NextInt()
        {
            Span<byte> b = stackalloc byte[4];
            Fill(b);
            return BitConverter.ToInt32(b);
        }

        public override long NextLong()
        {
            Span<byte> b = stackalloc byte[8];
            Fill(b);
            return BitConverter.ToInt64(b);
        }

        private void Fill(Span<byte> buffer)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                var counterBytes = BitConverter.GetBytes(counter++);
                var combined = new byte[state.Length + counterBytes.Length];
                Array.Copy(state, 0, combined, 0, state.Length);
                Array.Copy(counterBytes, 0, combined, state.Length, counterBytes.Length);
                
                var hash = sha256.ComputeHash(combined);
                int toCopy = Math.Min(hash.Length, buffer.Length - offset);
                hash.AsSpan(0, toCopy).CopyTo(buffer.Slice(offset));
                offset += toCopy;
            }
        }
    }
}