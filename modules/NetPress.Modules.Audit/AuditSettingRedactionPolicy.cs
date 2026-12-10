using System.Text;
using NetPress.Audit;

namespace NetPress.Modules.Audit;

/// <summary>
/// 审计日志设置与字段脱敏策略（Shell 单例）：汇总各插件声明的 <see cref="AuditSensitiveSetting"/>，
/// 并与内置敏感字段词表及 <c>*key</c> / <c>*keys</c> 标识符后缀规则取并集。
/// </summary>
internal sealed class AuditSettingRedactionPolicy
{
    private static readonly string[] SecretHints =
    [
        "password", "passphrase", "secret", "token", "auth", "bearer",
        "apikey", "api_key", "privatekey", "private_key", "signingkey", "signing_key",
        "clientsecret", "client_secret", "accesskey", "access_key", "credential", "webhook",
        "masterkey", "encryptionkey", "licensekey", "passkey",
    ];

    private readonly Dictionary<string, SettingRule> _rules = new(StringComparer.Ordinal);

    /// <summary>无任何插件自定义声明时的默认脱敏策略（仅启用内置启发式规则）。</summary>
    public static AuditSettingRedactionPolicy Default { get; } = new([]);

    public AuditSettingRedactionPolicy(IEnumerable<AuditSensitiveSetting> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);

        var builders = new Dictionary<string, SettingRuleBuilder>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (!builders.TryGetValue(declaration.SettingKey, out var builder))
            {
                builder = new SettingRuleBuilder();
                builders[declaration.SettingKey] = builder;
            }

            if (declaration.RedactAll)
            {
                builder.RedactAll = true;
            }
            else
            {
                foreach (var pattern in declaration.Fields)
                {
                    builder.AddPattern(pattern);
                }
            }
        }

        foreach (var (key, builder) in builders)
        {
            _rules[key] = builder.Snapshot();
        }
    }

    /// <summary>检查某组设置是否被声明为整组敏感（不记录任何属性名与前后值）。</summary>
    public bool IsWholeSettingSensitive(string settingKey) =>
        _rules.TryGetValue(settingKey, out var rule) && rule.RedactAll;

    /// <summary>获取某组设置对应的合并规则；无自定义声明时为 <see langword="null"/>。</summary>
    public SettingRule? RuleFor(string settingKey) =>
        _rules.GetValueOrDefault(settingKey);

    /// <summary>仅使用内置词表与终结 <c>key</c>/<c>keys</c> 词元规则判断属性或字段名是否敏感。</summary>
    public static bool IsBuiltInSecret(string name)
    {
        foreach (var hint in SecretHints)
        {
            if (name.Contains(hint, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return EndsWithKeyToken(name.AsSpan());
    }

    private static bool EndsWithKeyToken(ReadOnlySpan<char> name)
    {
        int start;
        if (name.EndsWith("keys", StringComparison.OrdinalIgnoreCase))
        {
            start = name.Length - 4;
        }
        else if (name.EndsWith("key", StringComparison.OrdinalIgnoreCase))
        {
            start = name.Length - 3;
        }
        else
        {
            return false;
        }

        if (start == 0)
        {
            return true;
        }

        var prev = name[start - 1];
        if (!char.IsAsciiLetter(prev))
        {
            return true;
        }

        // camelCase / PascalCase 边界：如 masterKey、signingKeys
        if (char.IsAsciiLetterLower(prev) && char.IsAsciiLetterUpper(name[start]))
        {
            return true;
        }

        // 缩写前缀边界：如 APIKey、SSHKey，但不误伤全大写的 HOTKEY / MONKEY
        return char.IsAsciiLetterUpper(prev)
            && char.IsAsciiLetterUpper(name[start])
            && char.IsAsciiLetterLower(name[start + 1]);
    }

    internal sealed class SettingRule
    {
        private readonly HashSet<string> _anyDepthNames;
        private readonly PathSegment[][] _anchoredPaths;

        public SettingRule(bool redactAll, HashSet<string> anyDepthNames, PathSegment[][] anchoredPaths)
        {
            RedactAll = redactAll;
            _anyDepthNames = anyDepthNames;
            _anchoredPaths = anchoredPaths;
        }

        public bool RedactAll { get; }

        public bool IsSensitive(string? propertyName, IReadOnlyList<string?> path)
        {
            if (propertyName is not null && (IsBuiltInSecret(propertyName) || _anyDepthNames.Contains(propertyName)))
            {
                return true;
            }

            foreach (var segments in _anchoredPaths)
            {
                if (Matches(segments, path))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Matches(PathSegment[] segments, IReadOnlyList<string?> path)
        {
            if (segments.Length != path.Count)
            {
                return false;
            }

            for (var i = 0; i < segments.Length; i++)
            {
                var seg = segments[i];
                if (seg.IsWildcard)
                {
                    continue;
                }

                var actual = path[i];
                if (actual is null || !string.Equals(actual, seg.Literal, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
    }

    internal readonly record struct PathSegment(string? Literal, bool IsWildcard);

    private sealed class SettingRuleBuilder
    {
        private readonly HashSet<string> _anyDepthNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<PathSegment[]> _anchoredPaths = [];

        public bool RedactAll { get; set; }

        public void AddPattern(string pattern)
        {
            var segments = new List<PathSegment>();
            var literal = new StringBuilder();
            var hasLiteral = false;
            var hasWildcard = false;
            var sawUnescapedDot = false;

            for (var i = 0; i < pattern.Length; i++)
            {
                var ch = pattern[i];
                if (ch == '\\' && i + 1 < pattern.Length)
                {
                    literal.Append(pattern[++i]);
                    hasLiteral = true;
                    continue;
                }

                if (ch == '.')
                {
                    sawUnescapedDot = true;
                    segments.Add(hasWildcard
                        ? new PathSegment(null, IsWildcard: true)
                        : new PathSegment(literal.ToString(), IsWildcard: false));
                    literal.Clear();
                    hasLiteral = false;
                    hasWildcard = false;
                    continue;
                }

                if (ch == '*' && !hasLiteral)
                {
                    hasWildcard = true;
                    continue;
                }

                literal.Append(ch);
                hasLiteral = true;
            }

            segments.Add(hasWildcard
                ? new PathSegment(null, IsWildcard: true)
                : new PathSegment(literal.ToString(), IsWildcard: false));

            if (!sawUnescapedDot && segments.Count == 1 && !segments[0].IsWildcard && segments[0].Literal is { } single)
            {
                _anyDepthNames.Add(single);
            }
            else
            {
                _anchoredPaths.Add([.. segments]);
            }
        }

        public SettingRule Snapshot() =>
            new(RedactAll, new HashSet<string>(_anyDepthNames, StringComparer.OrdinalIgnoreCase), [.. _anchoredPaths]);
    }
}
