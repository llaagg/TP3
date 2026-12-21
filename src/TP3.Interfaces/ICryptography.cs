namespace TP3.Interfaces;

/// <summary>Creates and checks detached signatures. Callers must establish trust in verification keys.</summary>
public interface ICryptography
{
    byte[] Sign(ReadOnlyMemory<byte> message);
    bool Verify(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> signature, string publicKey);
}
