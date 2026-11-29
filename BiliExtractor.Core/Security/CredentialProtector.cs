using System.Security.Cryptography;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Security;

public static class CredentialProtector
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    private const int HeaderSize = 1 + NonceSize + TagSize;
    private const byte FormatVersion = 1;

    public static byte[] GenerateKey() => RandomNumberGenerator.GetBytes(KeySize);

    public static byte[] Encrypt(byte[] plaintext, byte[] key)
    {
        ValidateKey(key);
        ArgumentNullException.ThrowIfNull(plaintext);

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[plaintext.Length];

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }

        var payload = new byte[HeaderSize + cipher.Length];
        payload[0] = FormatVersion;
        nonce.CopyTo(payload, 1);
        tag.CopyTo(payload, 1 + NonceSize);
        cipher.CopyTo(payload, HeaderSize);
        return payload;
    }

    public static byte[] Decrypt(byte[] payload, byte[] key)
    {
        ValidateKey(key);
        ArgumentNullException.ThrowIfNull(payload);

        if (payload.Length < HeaderSize)
        {
            throw new BiliException(BiliErrorKind.Credential, "本地凭证数据已损坏。");
        }

        if (payload[0] != FormatVersion)
        {
            throw new BiliException(BiliErrorKind.Credential, "本地凭证格式版本不受支持。");
        }

        var nonce = payload.AsSpan(1, NonceSize);
        var tag = payload.AsSpan(1 + NonceSize, TagSize);
        var cipher = payload.AsSpan(HeaderSize);
        var plaintext = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plaintext);
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            throw new BiliException(
                BiliErrorKind.Credential,
                "凭证解密失败：密钥不匹配或数据被篡改。",
                null,
                ex);
        }
    }

    private static void ValidateKey(byte[] key)
    {
        if (key is null || key.Length != KeySize)
        {
            throw new ArgumentException("AES-256-GCM 密钥必须是 32 字节。", nameof(key));
        }
    }
}