using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.E2E.Tests;

/// <summary>
/// 读投递目录里的一封 .eml 的纯文本正文。E2E 工程不引用任何程序集（宿主与命令行是被测的两个进程），
/// 所以没有 MimeKit，这里按头里的传输编码自己解一下（账户邮件只有一个 text/plain 部分）。
/// </summary>
internal static partial class MailBody
{
    /// <summary>正文；文件还在写就返回空串（调用方会重试）。</summary>
    /// <param name="path">.eml 路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>正文。</returns>
    public static async Task<string> ReadAsync(string path, CancellationToken cancellationToken)
    {
        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (IOException)
        {
            return "";
        }

        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var separator = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator < 0)
        {
            return normalized;
        }

        var headers = normalized[..separator];
        var body = normalized[(separator + 2)..];
        if (headers.Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(WhitespacePattern().Replace(body, "")));
        }

        if (headers.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetString([.. Bytes(body.Replace("=\n", "", StringComparison.Ordinal))]);
        }

        return body;
    }

    private static IEnumerable<byte> Bytes(string quotedPrintable)
    {
        for (var i = 0; i < quotedPrintable.Length; i++)
        {
            if (quotedPrintable[i] == '=' && i + 2 < quotedPrintable.Length)
            {
                yield return Convert.ToByte(quotedPrintable.Substring(i + 1, 2), 16);
                i += 2;
            }
            else
            {
                yield return (byte)quotedPrintable[i];
            }
        }
    }

    [GeneratedRegex(@"\s")]
    private static partial Regex WhitespacePattern();
}
