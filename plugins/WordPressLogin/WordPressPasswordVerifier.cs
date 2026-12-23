using System.Security.Cryptography;
using System.Text;

namespace NetPress.Plugins.WordPressLogin;

/// <summary>WordPress 历史密码格式校验器（支持 phpass <c>$P$</c> 与 WordPress 6.8+ <c>$wp$2y$</c> bcrypt）。</summary>
public static class WordPressPasswordVerifier
{
    internal const int MaxPasswordUtf8Bytes = 4096;
    private static ReadOnlySpan<byte> PhpassAlphabet => "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"u8;

    /// <summary>核验 WordPress phpass 便携式 MD5 密码哈希（<c>$P$</c>）。严格按原文校验，不执行 <c>Trim()</c>。</summary>
    /// <param name="storedHash">数据库中存储的 <c>$P$</c> 哈希字符串（长度固定 34）。</param>
    /// <param name="password">用户输入的明文密码原文。</param>
    /// <returns>匹配时返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool VerifyPhpass(string storedHash, string password)
    {
        if (string.IsNullOrEmpty(storedHash) || password is null)
        {
            return false;
        }

        if (storedHash.Length != 34 || !storedHash.StartsWith("$P$", StringComparison.Ordinal) || !Ascii.IsValid(storedHash))
        {
            return false;
        }

        var countLog2 = PhpassAlphabet.IndexOf((byte)storedHash[3]);
        if (countLog2 is < 7 or > 30)
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(password) > MaxPasswordUtf8Bytes)
        {
            return false;
        }

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        Span<byte> saltBytes = stackalloc byte[8];
        Encoding.ASCII.GetBytes(storedHash.AsSpan(4, 8), saltBytes);

        var buffer = new byte[16 + passwordBytes.Length];
        saltBytes.CopyTo(buffer);
        passwordBytes.CopyTo(buffer.AsSpan(8));

        Span<byte> hash = stackalloc byte[16];
#pragma warning disable CA5351 // 兼容 WordPress 历史 phpass MD5 格式，仅用于旧密文核验与原地升级
        MD5.HashData(buffer.AsSpan(0, 8 + passwordBytes.Length), hash);
        passwordBytes.CopyTo(buffer.AsSpan(16));
        var count = 1 << countLog2;
        for (var i = 0; i < count; i++)
        {
            hash.CopyTo(buffer);
            MD5.HashData(buffer, hash);
        }
#pragma warning restore CA5351

        Span<byte> actual = stackalloc byte[22];
        EncodePhpass64(hash, actual);

        Span<byte> expected = stackalloc byte[22];
        Encoding.ASCII.GetBytes(storedHash.AsSpan(12, 22), expected);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>核验 WordPress <c>$wp$2y$</c>（HMAC-SHA384 预哈希 + Base64 + bcrypt）密码哈希。严格按原文校验，不执行 <c>Trim()</c>。</summary>
    /// <param name="storedHash">数据库中存储的 <c>$wp$2y$</c> 哈希字符串（长度固定 63）。</param>
    /// <param name="password">用户输入的明文密码原文。</param>
    /// <returns>匹配时返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    public static bool VerifyWpBcrypt(string storedHash, string password)
    {
        if (string.IsNullOrEmpty(storedHash) || password is null)
        {
            return false;
        }

        if (storedHash.Length != 63 || !storedHash.StartsWith("$wp$2y$", StringComparison.Ordinal) || !Ascii.IsValid(storedHash))
        {
            return false;
        }

        if (storedHash[9] != '$' || !char.IsAsciiDigit(storedHash[7]) || !char.IsAsciiDigit(storedHash[8]))
        {
            return false;
        }

        var cost = ((storedHash[7] - '0') * 10) + (storedHash[8] - '0');
        if (cost is < 4 or > 31)
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(password) > MaxPasswordUtf8Bytes)
        {
            return false;
        }

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        Span<byte> mac = stackalloc byte[HMACSHA384.HashSizeInBytes];
        HMACSHA384.HashData("wp-sha384"u8, passwordBytes, mac);
        var prehashed = Convert.ToBase64String(mac);

        try
        {
            return BCrypt.Net.BCrypt.Verify(prehashed, storedHash[3..]);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return false;
        }
    }

    private static void EncodePhpass64(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var alphabet = PhpassAlphabet;
        var i = 0;
        var o = 0;
        while (i < input.Length)
        {
            int value = input[i++];
            output[o++] = alphabet[value & 0x3f];
            if (i < input.Length)
            {
                value |= input[i] << 8;
            }

            output[o++] = alphabet[(value >> 6) & 0x3f];
            if (i++ >= input.Length)
            {
                break;
            }

            if (i < input.Length)
            {
                value |= input[i] << 16;
            }

            output[o++] = alphabet[(value >> 12) & 0x3f];
            if (i++ >= input.Length)
            {
                break;
            }

            output[o++] = alphabet[(value >> 18) & 0x3f];
        }
    }
}
