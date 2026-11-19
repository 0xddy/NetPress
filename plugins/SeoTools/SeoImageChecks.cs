using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Blocks;

namespace NetPress.Plugins.SeoTools;

/// <summary>按正文中可读取的图片属性检查替代文本。</summary>
internal static partial class SeoImageChecks
{
    private static readonly IReadOnlyDictionary<string, string[]> RedundantPrefixes = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["ar"] = ["صورة لـ", "صورة ل", "لقطة لـ"],
        ["cs"] = ["fotografie", "fotka", "obrázek", "snímek"],
        ["de"] = ["bild von", "foto von", "aufnahme von", "abbildung von", "screenshot von"],
        ["el"] = ["εικόνα του", "εικόνα της", "φωτογραφία του", "φωτογραφία της"],
        ["en"] = ["picture of", "photo of", "photograph of", "image of", "screenshot of", "illustration of", "drawing of"],
        ["es"] = ["imagen de", "foto de", "fotografía de", "captura de pantalla de", "ilustración de"],
        ["fa"] = ["تصویر از", "عکس از", "اسکرین شات از"],
        ["fr"] = ["image de", "image d'", "photo de", "photo d'", "photographie de", "capture d'écran de", "illustration de"],
        ["he"] = ["תמונה של", "צילום של", "צילום מסך של"],
        ["hu"] = ["kép erről", "fotó erről", "fénykép erről", "képernyőkép erről"],
        ["id"] = ["gambar dari", "foto dari", "tangkapan layar dari"],
        ["it"] = ["immagine di", "foto di", "fotografia di", "schermata di", "illustrazione di"],
        ["ja"] = ["画像：", "画像:", "写真：", "写真:", "イラスト：", "スクリーンショット："],
        ["nb"] = ["bilde av", "foto av", "fotografi av", "skjermbilde av"],
        ["nl"] = ["afbeelding van", "foto van", "plaatje van", "schermafbeelding van"],
        ["pl"] = ["zdjęcie przedstawiające", "obraz przedstawiający", "fotografia przedstawiająca", "zrzut ekranu"],
        ["pt"] = ["imagem de", "foto de", "fotografia de", "captura de tela de", "ilustração de"],
        ["ru"] = ["изображение", "фотография", "фото", "скриншот"],
        ["sk"] = ["fotografia", "fotka", "obrázok", "snímka"],
        ["sv"] = ["bild av", "foto av", "fotografi av", "skärmbild av"],
        ["tr"] = ["görüntüsü", "resmi", "fotoğrafı", "ekran görüntüsü"],
        // NetPress 为中文补充短语，Yoast 28.9 未提供中文冗语词表。
        ["zh"] = ["这是一张", "照片显示", "图片显示", "图像显示", "這是一張", "照片顯示", "圖片顯示", "圖像顯示"],
    };

    private static readonly HashSet<string> EnglishWordsExcludedInOtherLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "pic", "alt", "null", "todo", "na",
    };

    /// <summary>为可分析的替代文本返回汇总检查。</summary>
    public static SeoAssessmentCheck[] Analyze(BlockTree body, string keyphrase, string locale)
    {
        var images = Images(body).ToArray();
        if (images.Length == 0)
            return [];

        var separator = locale.AsSpan().IndexOfAny('-', '_');
        var language = (separator < 0 ? locale : locale[..separator]).ToLowerInvariant();
        var japanese = language == "ja";
        var tooShort = japanese ? 5 : 10;
        var tooLong = japanese ? 100 : 200;
        var prefixes = RedundantPrefixes.GetValueOrDefault(language);
        var english = language == "en";
        var useEnglishPhrases = (prefixes is not null && language != "zh") || language == "ca";

        var checks = new List<SeoAssessmentCheck>(5)
        {
            Check("alt-length", images.Count(image => image.Alt.Length <= tooShort || image.Alt.Length >= tooLong), 6),
            Check("alt-duplicate", DuplicateCount(images), 6),
        };

        if (prefixes is not null)
            checks.Add(Check("alt-redundant", images.Count(image => HasRedundantPrefix(image.Alt, prefixes, language)), 6));

        checks.Add(Check("alt-description", images.Count(image => IsNonDescriptive(image, english, useEnglishPhrases)), 3));

        var phrase = SeoText.Plain(keyphrase);
        if (phrase is not null)
        {
            var exact = phrase.Length > 1 && (phrase[0], phrase[^1]) is ('"', '"') or ('“', '”') or ('«', '»');
            var words = Tokenize(exact ? phrase[1..^1] : phrase);
            if (words.Length > 0)
                checks.Add(StuffingCheck(images, words, exact));
        }

        return [.. checks];
    }

    private static SeoAssessmentCheck Check(string code, int count, int warning) =>
        SeoAssessmentCheck.Create(code, count == 0 ? 9 : warning, count);

    private static IEnumerable<Image> Images(BlockTree body)
    {
        var remaining = new Stack<Block>(body.Blocks?.Reverse() ?? []);
        while (remaining.TryPop(out var block))
        {
            if (block is null || block.Visibility is { ValueKind: JsonValueKind.False } || block.NeedsReview)
                continue;

            if (block.Type == "core/gallery" && Attribute(block, "dynamicContent") is { ValueKind: JsonValueKind.Object } dynamicContent
                && dynamicContent.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String
                && source.GetString() == "core/attached-media")
            {
                continue;
            }

            foreach (var child in block.Children?.Reverse() ?? [])
                remaining.Push(child);

            switch (block.Type)
            {
                case "core/image" when !block.GetBoolean("isDecorative"):
                    var url = block.GetString("src");
                    if (string.IsNullOrWhiteSpace(url))
                        url = block.GetString("url");
                    if (AuthoredImage(block, block.GetString("alt"), url, "media", "id") is { } image)
                        yield return image;
                    break;
                case "core/media-text" when block.GetString("mediaType") != "video" && !block.GetBoolean("useFeaturedImage"):
                    if (AuthoredImage(block, block.GetString("mediaAlt"), block.GetString("mediaUrl"), "mediaId") is { } media)
                        yield return media;
                    break;
                case SeoStructuredBlocks.HowTo:
                    foreach (var item in SeoStructuredBlocks.Items(block))
                    {
                        if (item.Image is { } stepImage && IsHowToSource(stepImage)
                            && CreateImage(item.AlternativeText, stepImage) is { } step)
                        {
                            yield return step;
                        }
                    }
                    break;
                case "core/html" or "core/freeform":
                    foreach (var inline in InlineImages(block.GetString("html")))
                        yield return inline;
                    break;
                case "core/paragraph" or "core/heading" or "core/list-item":
                    foreach (var inline in InlineImages(block.GetString("text")))
                        yield return inline;
                    break;
            }
        }
    }

    private static JsonElement? Attribute(Block block, string name) =>
        block.Attrs is { ValueKind: JsonValueKind.Object } attrs && attrs.TryGetProperty(name, out var value) ? value : null;

    private static long MediaId(Block block, string name) =>
        Attribute(block, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var id) && id > 0 ? id : 0;

    private static bool IsHowToSource(string source)
    {
        var value = source.Trim();
        return !value.StartsWith("//", StringComparison.Ordinal) && !value.Any(character => char.IsControl(character) || character == '\\')
            && (value.StartsWith('/') || Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.UserInfo.Length == 0);
    }

    private static Image? AuthoredImage(Block block, string? alt, string? source, string mediaKey, string? legacyKey = null)
    {
        // 绑定值和附件默认替代文本由渲染时解析。这里使用随正文保存的值。
        var id = MediaId(block, mediaKey);
        if (id == 0 && legacyKey is not null)
            id = MediaId(block, legacyKey);
        return id > 0 || !string.IsNullOrWhiteSpace(source) ? CreateImage(alt, source, id) : null;
    }

    private static Image? CreateImage(string? alt, string? source, long id = 0)
    {
        if (string.IsNullOrWhiteSpace(alt))
            return null;
        var text = Whitespace().Replace(alt, " ").Trim()
            .Replace(" 。", "。", StringComparison.Ordinal).Replace("。 ", "。", StringComparison.Ordinal);
        if (text.EndsWith(" .", StringComparison.Ordinal))
            text = text[..^2] + ".";
        return new Image(text, source?.Trim() ?? "", id);
    }

    private static IEnumerable<Image> InlineImages(string? markup)
    {
        if (markup?.Contains("<img", StringComparison.OrdinalIgnoreCase) != true)
            yield break;

        foreach (Match tag in HtmlTags().Matches(markup))
        {
            if (!tag.Groups["image"].Success)
                continue;

            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match attr in HtmlAttributes().Matches(tag.Groups["image"].Value))
            {
                var value = attr.Groups["double"].Success ? attr.Groups["double"].Value
                    : attr.Groups["single"].Success ? attr.Groups["single"].Value : attr.Groups["bare"].Value;
                attrs.TryAdd(attr.Groups["name"].Value, WebUtility.HtmlDecode(value));
            }

            var id = 0L;
            if (attrs.TryGetValue("class", out var classes))
            {
                var match = WordPressImageId().Match(classes);
                long.TryParse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out id);
            }
            if (CreateImage(attrs.GetValueOrDefault("alt"), attrs.GetValueOrDefault("src"), id) is { } image)
                yield return image;
        }
    }

    private static int DuplicateCount(Image[] images)
    {
        // 区块可携带附件 ID，HTML 也可能只留下相同地址。已知地址只有唯一 ID 时共享它。
        var idsBySource = images.Where(image => image.Id > 0 && image.Source.Length > 0)
            .GroupBy(image => image.Source, StringComparer.Ordinal)
            .Select(group => (group.Key, Ids: group.Select(image => image.Id).Distinct().Take(2).ToArray()))
            .Where(group => group.Ids.Length == 1)
            .ToDictionary(group => group.Key, group => group.Ids[0], StringComparer.Ordinal);

        return images.Select((image, index) =>
            {
                var id = image.Id > 0 ? image.Id : idsBySource.GetValueOrDefault(image.Source);
                var identity = id > 0 ? new ImageIdentity(id, "", 0)
                    : image.Source.Length > 0 ? new ImageIdentity(0, image.Source, 0)
                    : new ImageIdentity(0, "", index + 1);
                return (image.Alt, Identity: identity);
            })
            .GroupBy(image => image.Alt, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Select(image => image.Identity).Distinct().ToArray())
            .Where(group => group.Length > 1)
            .SelectMany(group => group)
            .Distinct()
            .Count();
    }

    private static bool HasRedundantPrefix(string alt, string[] prefixes, string language)
    {
        var start = alt.Replace('’', '\'');
        if (language == "en")
            start = EnglishArticle().Replace(start, "");
        return prefixes.Any(prefix => start.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (language == "zh" || start.Length == prefix.Length || !char.IsLetterOrDigit(start[prefix.Length]) || char.IsPunctuation(prefix[^1])));
    }

    private static bool IsNonDescriptive(Image image, bool english, bool useEnglishPhrases)
    {
        var alt = DirectionMarks().Replace(image.Alt, "").Trim();
        if (alt.EnumerateRunes().All(rune => Rune.IsNumber(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune) || Rune.IsWhiteSpace(rune))
            || ImageExtension().IsMatch(alt) ||
            CameraName().IsMatch(alt) || DatedImageName().IsMatch(alt) || MatchesFileName(alt, image.Source))
        {
            return true;
        }
        if (!useEnglishPhrases)
            return false;

        var phrase = TrailingNumber().Replace(alt, "").TrimEnd();
        return (english || !EnglishWordsExcludedInOtherLanguages.Contains(phrase)) && GenericEnglish().IsMatch(phrase);
    }

    private static bool MatchesFileName(string alt, string source)
    {
        var suffix = source.AsSpan().IndexOfAny('?', '#');
        var path = suffix < 0 ? source : source[..suffix];
        var fileName = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        if (fileName.Length == 0)
            return false;
        var extension = fileName.LastIndexOf('.');
        var stem = extension > 0 ? fileName[..extension] : fileName;
        return alt.Equals(fileName, StringComparison.OrdinalIgnoreCase)
            || alt.Equals(stem, StringComparison.OrdinalIgnoreCase)
            || MatchesOriginalFileStem(alt, stem);
    }

    private static bool MatchesOriginalFileStem(string alt, string stem)
    {
        const int maximumSuffixLength = 64;
        var start = Math.Max(0, stem.Length - maximumSuffixLength);
        var original = stem[..start] + ImageSizeSuffix().Replace(stem[start..], "");
        return alt.Equals(original, StringComparison.OrdinalIgnoreCase);
    }

    private static SeoAssessmentCheck StuffingCheck(Image[] images, string[] phrase, bool exact)
    {
        var occurrences = images.Select(image => Sentences().Split(image.Alt).Sum(sentence => CountPhrase(Tokenize(sentence), phrase, exact)))
            .Where(count => count >= 2)
            .ToArray();
        return Check("alt-stuffing", occurrences.Length, exact || occurrences.Any(count => count > 2) ? 3 : 6);
    }

    private static int CountPhrase(string[] tokens, string[] phrase, bool exact)
    {
        if (tokens.Length < phrase.Length)
            return 0;

        if (!exact)
        {
            var counts = tokens.CountBy(word => word, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
            return phrase.CountBy(word => word, StringComparer.OrdinalIgnoreCase)
                .Min(word => counts.GetValueOrDefault(word.Key) / word.Value);
        }

        var matches = 0;
        var start = 0;
        while (start <= tokens.Length - phrase.Length)
        {
            if (tokens.Skip(start).Take(phrase.Length).SequenceEqual(phrase, StringComparer.OrdinalIgnoreCase))
            {
                matches++;
                start += phrase.Length;
            }
            else
            {
                start++;
            }
        }
        return matches;
    }

    private static string[] Tokenize(string value) =>
        Words().Matches(value).Select(match => match.Value.Replace('’', '\'')).ToArray();

    private sealed record Image(string Alt, string Source, long Id);
    private readonly record struct ImageIdentity(long Id, string Source, int Node);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("""
        <!--[\s\S]*?(?:-->|\z)|<(?<raw>script|style|textarea|title|xmp|iframe|noembed|noframes|template)(?=[\s/>])(?:[^"'<>]|"[^"]*"|'[^']*')*>[\s\S]*?(?:</\k<raw>\s*>|\z)|<img(?=[\s/>])(?<image>(?:[^"'<>]|"[^"]*"|'[^']*')*)>|</?[a-z][a-z0-9:-]*(?=[\s/>])(?:[^"'<>]|"[^"]*"|'[^']*')*>
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTags();

    [GeneratedRegex("""
        (?<name>[^\s/="'<>]+)(?:\s*=\s*(?:"(?<double>[^"]*)"|'(?<single>[^']*)'|(?<bare>[^\s"'=<>]+)))?
        """, RegexOptions.CultureInvariant)]
    private static partial Regex HtmlAttributes();

    [GeneratedRegex(@"(?:^|\s)wp-image-(?<id>[1-9][0-9]*)(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex WordPressImageId();

    [GeneratedRegex(@"\A(?:a|an|the)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishArticle();

    [GeneratedRegex(@"[\u200E\u200F\u061C\u202A-\u202E\u2066-\u2069]")]
    private static partial Regex DirectionMarks();

    [GeneratedRegex(@"\.(?:jpe?g|png|gif|webp|avif|svg|heic|heif|bmp|tiff?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImageExtension();

    [GeneratedRegex(@"\A(?:img|dscn?|pxl|dji|gopr|mvimg)[_-]?[0-9][0-9_-]*(?:\s*\([0-9]+\))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CameraName();

    [GeneratedRegex(@"\A(?:whatsapp\s+[\p{L}\p{M}]+\s+|(?:screenshot|screen\s+shot)(?:\s+from)?[\s_(-]*)\p{N}[\p{N}\p{P}\p{S}\s]*(?:[\p{L}\p{M}][\p{N}\p{P}\p{S}\s]*){0,5}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DatedImageName();

    [GeneratedRegex(@"[\s_-]*\(?\p{N}+[\s\p{P}]*\z")]
    private static partial Regex TrailingNumber();

    [GeneratedRegex(@"\A(?:(?:(?:a|an|the) )?(?:(?:product|gallery|featured|hero|main|background|header) )?(?:picture|photo|image|img|pic|screenshot)|(?:(?:a|an|the) )?(?:product|gallery|header|background)|untitled(?: design)?|unnamed|file(?: name)?|download|placeholder|default|none|n/a|na|null|undefined|todo|(?:add )?alt(?: text)?|alternative text|(?:image |picture )?description|insert description here|no image(?: available)?|image not found|coming soon|thumbnail|profile picture)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericEnglish();

    [GeneratedRegex(@"(?:-(?:scaled|edited(?:-[0-9]+)?|e[0-9]{10,}))*(?:[-_](?:[0-9]+x[0-9]*|x[0-9]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageSizeSuffix();

    [GeneratedRegex(@"[.!?。！？؛؟]+")]
    private static partial Regex Sentences();

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:['’][\p{L}\p{M}\p{N}]+)*")]
    private static partial Regex Words();
}
