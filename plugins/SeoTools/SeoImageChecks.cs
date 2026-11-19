using System.Text;
using System.Text.RegularExpressions;
using NetPress.Rendering;

namespace NetPress.Plugins.SeoTools;

/// <summary>按页面实际输出的图片检查替代文本。</summary>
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
    public static SeoAssessmentCheck[] Analyze(IReadOnlyList<ContentImage> output, string keyphrase, string locale)
    {
        var images = output.Select(CreateImage).OfType<Image>().ToArray();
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

    private static Image? CreateImage(ContentImage image)
    {
        if (string.IsNullOrWhiteSpace(image.Alt))
            return null;
        var text = Whitespace().Replace(image.Alt, " ").Trim()
            .Replace(" 。", "。", StringComparison.Ordinal).Replace("。 ", "。", StringComparison.Ordinal);
        if (text.EndsWith(" .", StringComparison.Ordinal))
            text = text[..^2] + ".";
        return new Image(text, image.Source, image.MediaId ?? 0);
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
