using System.Security.Cryptography;
using System.Text;

namespace Lab3;

// Private messages are encrypted with AES-256-GCM. The key comes from the passphrase through PBKDF2.
public sealed class Crypto
{
    private const int Iterations = 600_000; // makes every guess of the passphrase slow
    private const int KeySize = 32;         // bytes = AES-256
    private const int NonceSize = 12;       // bytes
    private const int TagSize = 16;         // bytes

    // The salt is fixed: every peer must get the same key from the same passphrase.
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("pr-labs/lab3 chat key");

    private readonly byte[] _key;

    public Crypto(string passphrase) =>
        _key = Rfc2898DeriveBytes.Pbkdf2(passphrase, Salt, Iterations, HashAlgorithmName.SHA256, KeySize);

    // context is not encrypted and not sent; both sides build it, and the tag checks that they agree.
    // Returns a new random nonce and the encrypted text followed by the tag.
    public (byte[] Nonce, byte[] Data) Encrypt(string text, string context)
    {
        byte[] plain = Encoding.UTF8.GetBytes(text);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize); // never reused: new for every message
        byte[] data = new byte[plain.Length + TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length),
                    Encoding.UTF8.GetBytes(context));
        return (nonce, data);
    }

    // Returns null if the passphrase is different, or if anything was changed on the way.
    public string? Decrypt(byte[] nonce, byte[] data, string context)
    {
        if (nonce.Length != NonceSize || data.Length < TagSize) return null;
        byte[] plain = new byte[data.Length - TagSize];

        using var aes = new AesGcm(_key, TagSize);
        try
        {
            aes.Decrypt(nonce, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length), plain,
                        Encoding.UTF8.GetBytes(context));
        }
        catch (CryptographicException) { return null; }
        return Encoding.UTF8.GetString(plain);
    }
}
