using System.Text;
using TP3.Security.Mnemonic.Core;
using TP3.Security.Mnemonic.Codec;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities.IO;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;

namespace TP3.Security;

public static partial class PgpCrypt
{
    /// <summary>
        /// Generates a PGP key pair and deterministic mnemonic phrase for recovery.
    /// Returns tuple with mnemonic phrase, public key (armored), and private key (armored).
    /// </summary>
    public static (string mnemonic, string publicKey, string privateKey) GenerateKeyPair(
        string userId
        )
    {
        // Generate mnemonic phrase
        using var seed = Seed.GenerateRandom();
        var creationTime = DateTime.UtcNow;
        var mnemonicPhrase = string.Join(" ", MnemonicEncoder.EncodeToPlaintext(seed, creationTime));
        
        // Use seed to generate deterministic RSA keys
        var (publicKey, privateKey) = GenerateRsaKeysFromSeed(seed.ToBytes(), userId, creationTime);
        
        return (mnemonicPhrase, publicKey, privateKey);
    }

    private static (string publicKey, string privateKey) GenerateRsaKeysFromSeed(byte[] seedBytes, string userId, DateTime creationTime)
    {
        // Use seed to create deterministic random for RSA key generation
        var deterministicRandom = new DeterministicRandom(seedBytes);
        
        // Generate RSA key pair
        var rsaKeyPairGenerator = new RsaKeyPairGenerator();
        rsaKeyPairGenerator.Init(new KeyGenerationParameters(deterministicRandom, 2048));
        var keyPair = rsaKeyPairGenerator.GenerateKeyPair();
        
        // Create PGP key ring
        var pgpKeyPair = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, keyPair, creationTime);
        
        var keyRingGenerator = new PgpKeyRingGenerator(
            PgpSignature.DefaultCertification,
            pgpKeyPair,
            userId,
            SymmetricKeyAlgorithmTag.Aes256,
            string.Empty.ToCharArray(),
            true,
            null,
            null,
            new SecureRandom());
        
        var secretKeyRing = keyRingGenerator.GenerateSecretKeyRing();
        var publicKeyRing = keyRingGenerator.GeneratePublicKeyRing();
        
        // Export keys as armored strings
        using var publicKeyStream = new MemoryStream();
        using var privateKeyStream = new MemoryStream();
        
        using (var armoredPublic = new ArmoredOutputStream(publicKeyStream))
        {
            publicKeyRing.Encode(armoredPublic);
        }
        
        using (var armoredPrivate = new ArmoredOutputStream(privateKeyStream))
        {
            secretKeyRing.Encode(armoredPrivate);
        }
        
        return (
            Encoding.UTF8.GetString(publicKeyStream.ToArray()),
            Encoding.UTF8.GetString(privateKeyStream.ToArray())
        );
    }

    /// <summary>
    /// Compares two armored public keys by key material. Armored text is not comparable
    /// because self-signatures embed the generation time.
    /// </summary>
    public static bool IsSamePublicKey(string left, string right)
    {
        return GetModulus(left) == GetModulus(right);
    }

    private static string GetModulus(string armored)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(armored));
        var ring = new PgpPublicKeyRingBundle(PgpUtilities.GetDecoderStream(stream)).GetKeyRings().Cast<PgpPublicKeyRing>().First();
        var key = ring.GetPublicKey();
        var rsa = (Org.BouncyCastle.Crypto.Parameters.RsaKeyParameters)key.GetKey();
        return rsa.Modulus.ToString(16) + ":" + rsa.Exponent.ToString(16);
    }

    /// <summary>
    /// Verifies if a mnemonic phrase is valid.
    /// </summary>
    public static bool IsValidMnemonic(string mnemonicPhrase)
    {
        if (string.IsNullOrWhiteSpace(mnemonicPhrase))
            return false;
        _ = Wordlist4096.WordList;
        try
        {
            var (seed, _) = MnemonicDecoder.DecodePlaintext(
                mnemonicPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            seed.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// Recovers PGP key pair from a mnemonic phrase.
    /// Returns tuple with mnemonic phrase (validated), public key (armored), and private key (armored).
    /// </summary>
    public static (string mnemonic, string publicKey, string privateKey) RecoverKeyPair(
        string mnemonicPhrase,
        string userId)
    {
        if (!IsValidMnemonic(mnemonicPhrase))
        {
            throw new ArgumentException("Invalid mnemonic phrase", nameof(mnemonicPhrase));
        }

        // Decode mnemonic to get seed
        var (seed, creationTime) = MnemonicDecoder.DecodePlaintext(
            mnemonicPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        using (seed)
        {
            var (publicKey, privateKey) = GenerateRsaKeysFromSeed(seed.ToBytes(), userId, creationTime);
            return (mnemonicPhrase, publicKey, privateKey);
        }
        
    }

    public static async Task<string> Encrypt(List<string> recipients, string privateKey, string input)
    {
        return await Task.Run(() =>
        {
            if(string.IsNullOrEmpty(privateKey))
            {
                throw new InvalidOperationException("PRIVATE_KEY_NOT_FOUND");
            }

            using var privateKeyStream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var outputStream = new MemoryStream();

            // Load private key for signing
            var privKeyRing = new PgpSecretKeyRingBundle(PgpUtilities.GetDecoderStream(privateKeyStream));
            PgpSecretKey? signingKey = null;
            foreach (PgpSecretKeyRing keyRing in privKeyRing.GetKeyRings())
            {
                foreach (PgpSecretKey key in keyRing.GetSecretKeys())
                {
                    if (key.IsSigningKey)
                    {
                        signingKey = key;
                        break;
                    }
                }
                if (signingKey != null) break;
            }
            
            if (signingKey == null)
                throw new InvalidOperationException("SIGNING_KEY_NOT_FOUND");
                
            var privKey = signingKey.ExtractPrivateKey(string.Empty.ToCharArray());

            // Load recipient public keys
            var encryptKeys = new List<PgpPublicKey>();
            foreach (var recipient in recipients)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
                    
                using var pubKeyStream = new MemoryStream(Encoding.UTF8.GetBytes(recipient));
                var pubKeyRing = new PgpPublicKeyRingBundle(PgpUtilities.GetDecoderStream(pubKeyStream));
                
                foreach (PgpPublicKeyRing keyRing in pubKeyRing.GetKeyRings())
                {
                    foreach (PgpPublicKey key in keyRing.GetPublicKeys())
                    {
                        if (key.IsEncryptionKey)
                        {
                            encryptKeys.Add(key);
                            break;
                        }
                    }
                }
            }

            if (encryptKeys.Count == 0)
                throw new InvalidOperationException("ENCRYPTION_KEYS_NOT_FOUND");

            // Encrypt and sign
            using var armoredOutputStream = new ArmoredOutputStream(outputStream);
            var encryptedDataGenerator = new PgpEncryptedDataGenerator(SymmetricKeyAlgorithmTag.Aes256, true, new SecureRandom());
            
            foreach (var key in encryptKeys)
            {
                encryptedDataGenerator.AddMethod(key);
            }

            using var encryptedOut = encryptedDataGenerator.Open(armoredOutputStream, new byte[1 << 16]);
            var compressedDataGenerator = new PgpCompressedDataGenerator(CompressionAlgorithmTag.Zip);
            using var compressedOut = compressedDataGenerator.Open(encryptedOut);
            
            var signatureGenerator = new PgpSignatureGenerator(signingKey.PublicKey.Algorithm, HashAlgorithmTag.Sha256);
            signatureGenerator.InitSign(PgpSignature.BinaryDocument, privKey);
            
            var onePassSignature = signatureGenerator.GenerateOnePassVersion(false);
            onePassSignature.Encode(compressedOut);

            var literalDataGenerator = new PgpLiteralDataGenerator();
            using var literalOut = literalDataGenerator.Open(compressedOut, PgpLiteralData.Binary, "data", DateTime.UtcNow, new byte[1 << 16]);
            
            var inputBytes = Encoding.UTF8.GetBytes(input);
            literalOut.Write(inputBytes, 0, inputBytes.Length);
            signatureGenerator.Update(inputBytes, 0, inputBytes.Length);
            
            literalOut.Dispose();
            
            signatureGenerator.Generate().Encode(compressedOut);
            
            compressedOut.Dispose();
            encryptedOut.Dispose();
            armoredOutputStream.Dispose();

            return Encoding.UTF8.GetString(outputStream.ToArray());
        });
    }

    /// <summary>Decrypts a message without verifying its signature or integrity.</summary>
    public static async Task<string> Decrypt(string privateKey, string encryptedData)
    {
        return await Task.Run(() =>
        {
            using var privateKeyStream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var encryptedStream = new MemoryStream(Encoding.UTF8.GetBytes(encryptedData));

            var privKeyRing = new PgpSecretKeyRingBundle(PgpUtilities.GetDecoderStream(privateKeyStream));
            var decoderStream = PgpUtilities.GetDecoderStream(encryptedStream);
            var pgpFactory = new PgpObjectFactory(decoderStream);

            PgpObject? obj = pgpFactory.NextPgpObject();
            PgpEncryptedDataList? encryptedDataList = null;

            if (obj is PgpEncryptedDataList list)
            {
                encryptedDataList = list;
            }
            else
            {
                obj = pgpFactory.NextPgpObject();
                if (obj is PgpEncryptedDataList list2)
                {
                    encryptedDataList = list2;
                }
            }

            if (encryptedDataList == null)
                throw new InvalidOperationException("ENCRYPTED_DATA_NOT_FOUND");

            PgpPrivateKey? privateKey2 = null;
            PgpPublicKeyEncryptedData? encryptedData2 = null;

            foreach (PgpPublicKeyEncryptedData pked in encryptedDataList.GetEncryptedDataObjects())
            {
                privateKey2 = privKeyRing.GetSecretKey(pked.KeyId)?.ExtractPrivateKey(string.Empty.ToCharArray());
                if (privateKey2 != null)
                {
                    encryptedData2 = pked;
                    break;
                }
            }

            if (privateKey2 == null)
                throw new InvalidOperationException("SECRET_KEY_NOT_FOUND");

            using var clearStream = encryptedData2!.GetDataStream(privateKey2);
            var pgpFact = new PgpObjectFactory(clearStream);
            var message = pgpFact.NextPgpObject();

            if (message is PgpCompressedData compressedData)
            {
                using var compressedStream = compressedData.GetDataStream();
                var pgpCompressedFactory = new PgpObjectFactory(compressedStream);
                message = pgpCompressedFactory.NextPgpObject();
                
                if (message is PgpOnePassSignatureList)
                {
                    message = pgpCompressedFactory.NextPgpObject();
                }
                
                if (message is PgpLiteralData literalData2)
                {
                    using var dataStream = literalData2.GetInputStream();
                    using var output = new MemoryStream();
                    Streams.PipeAll(dataStream, output);
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }

            if (message is PgpOnePassSignatureList)
            {
                message = pgpFact.NextPgpObject();
            }

            if (message is PgpLiteralData literalData)
            {
                using var dataStream = literalData.GetInputStream();
                using var output = new MemoryStream();
                Streams.PipeAll(dataStream, output);
                return Encoding.UTF8.GetString(output.ToArray());
            }

            throw new InvalidOperationException("MESSAGE_NOT_SIMPLE_ENCRYPTED_FILE");
        });
    }
}