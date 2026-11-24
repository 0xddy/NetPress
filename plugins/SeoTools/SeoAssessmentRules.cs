using System.Text;
using System.Text.RegularExpressions;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Rendering;

namespace NetPress.Plugins.SeoTools;

/// <summary>用同一套内容规则评估已保存的内容和编辑中的草稿。</summary>
internal static partial class SeoAssessmentRules
{
    public const int Revision = 2;

    public static SeoAssessment Analyze(SeoAssessmentInput input, IReadOnlyList<ContentImage> images, int version)
    {
        var facts = new BodyFacts();
        facts.Visit(input.Body.Blocks);
        var keyword = SeoText.Plain(input.Keyphrase) ?? "";
        var title = SeoText.Plain(input.SeoTitle) ?? SeoText.Plain(input.Title) ?? "";
        var description = SeoText.Plain(input.Description) ?? "";
        var text = string.Join(" ", facts.Paragraphs);
        var words = Units(text);
        var han = Han().IsMatch(text);
        var minimum = input.Cornerstone ? (han ? 480 : 600) : (han ? 240 : 300);
        var seo = new List<SeoAssessmentCheck>
        {
            Check("seo-title-length", title.Length is > 0 and <= 60),
            Check("seo-description-length", description.Length is >= 80 and <= 160, description.Length > 0 ? 6 : 3),
            Check("seo-text-length", words >= minimum, words >= minimum / 2 ? 6 : 3),
            Check("seo-links", facts.Links > 0, 6),
        };
        if (keyword.Length > 0)
        {
            var count = CountPhrase(text, keyword);
            seo.Add(Check("seo-title-keyphrase", CountPhrase(title, keyword) > 0));
            seo.Add(Check("seo-description-keyphrase", CountPhrase(description, keyword) > 0));
            seo.Add(Check("seo-slug-keyphrase", CountPhrase(Uri.UnescapeDataString(input.Slug).Replace('-', ' '), keyword) > 0, 6));
            seo.Add(Check("seo-introduction-keyphrase", facts.Paragraphs.Count > 0 && CountPhrase(facts.Paragraphs[0], keyword) > 0));
            seo.Add(SeoAssessmentCheck.Create("seo-keyphrase-density", count == 0 ? 3 : count * 100 > words * 4 ? 6 : 9, count));
        }

        var imageChecks = SeoImageChecks.Analyze(images, keyword, input.Locale);
        var readability = Readability(facts, words, han, input.Cornerstone);
        var scoring = seo.Concat(imageChecks).ToArray();
        return new SeoAssessment
        {
            Algorithm = Revision,
            ContentVersion = version,
            Seo = [.. seo],
            Readability = readability,
            Images = imageChecks,
            SeoScore = keyword.Length == 0 ? 0 : (int)Math.Round(scoring.Average(static check => check.Score) * 100 / 9, MidpointRounding.AwayFromZero),
            ReadabilityScore = ReadabilityScore(readability, input.Locale),
        };
    }

    public static SeoAssessment AnalyzeTerm(Term term, string title, string? description, SeoFeatures features, string locale)
    {
        var facts = new BodyFacts();
        foreach (var line in (term.Description ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (SeoText.Plain(line) is { } text)
                facts.Paragraphs.Add(text);
        }

        var copy = string.Join(" ", facts.Paragraphs);
        var meta = description ?? "";
        var keyphrase = SeoText.Plain(term.Fields.GetText(SeoFields.Keyphrase));
        var checks = new List<SeoAssessmentCheck>();
        if (features.SeoAnalysis)
        {
            checks.Add(Check("seo-title-length", title.Length is > 0 and <= 60));
            checks.Add(Check("seo-description-length", meta.Length is >= 80 and <= 160, meta.Length > 0 ? 6 : 3));
            checks.Add(Check("term-description-present", copy.Length > 0));
            if (keyphrase is not null)
            {
                checks.Add(Check("term-name-keyphrase", CountPhrase(term.Name, keyphrase) > 0, 6));
                checks.Add(Check("seo-title-keyphrase", CountPhrase(title, keyphrase) > 0));
                checks.Add(Check("seo-description-keyphrase", CountPhrase(meta, keyphrase) > 0));
                checks.Add(Check("seo-slug-keyphrase", CountPhrase(Uri.UnescapeDataString(term.Slug).Replace('-', ' '), keyphrase) > 0, 6));
                checks.Add(Check("term-description-keyphrase", CountPhrase(copy, keyphrase) > 0));
            }
        }

        var readability = features.Readability ? Readability(facts, Units(copy), Han().IsMatch(copy), cornerstone: false, includeHeadings: false) : [];
        return new SeoAssessment
        {
            Algorithm = Revision,
            ContentVersion = term.Version,
            Seo = [.. checks],
            Readability = readability,
            SeoScore = checks.Count == 0 || keyphrase is null ? 0 : (int)Math.Round(checks.Average(static check => check.Score) * 100 / 9, MidpointRounding.AwayFromZero),
            ReadabilityScore = ReadabilityScore(readability, locale),
        };
    }

    private static SeoAssessmentCheck[] Readability(BodyFacts facts, int words, bool han, bool cornerstone, bool includeHeadings = true)
    {
        if (words == 0)
            return [];
        var sentences = facts.Paragraphs.SelectMany(part => SentenceEnds().Split(part))
            .Select(Units).Where(static length => length > 0).ToArray();
        if (sentences.Length == 0)
            return [];
        var longSentences = sentences.Count(length => length > (han ? 48 : 24));
        var longParagraphs = facts.Paragraphs.Count(part => Units(part) > (han ? 220 : 150));
        var fraction = (double)longSentences / sentences.Length;
        var limit = cornerstone ? 0.20 : 0.25;
        var checks = new List<SeoAssessmentCheck>
        {
            SeoAssessmentCheck.Create("read-sentence-length", fraction <= limit ? 9 : fraction <= 0.40 ? 6 : 3, longSentences),
            SeoAssessmentCheck.Create("read-paragraph-length", longParagraphs == 0 ? 9 : longParagraphs == 1 ? 6 : 3, longParagraphs),
        };
        if (includeHeadings && words >= (han ? 360 : 300))
        {
            var expected = Math.Max(1, words / (han ? 450 : 350));
            checks.Add(Check("read-subheadings", facts.Headings >= expected, facts.Headings > 0 ? 6 : 3));
        }
        return [.. checks];
    }

    private static int ReadabilityScore(SeoAssessmentCheck[] checks, string locale)
    {
        if (checks.Length < 2)
            return 0;
        var language = locale.Split('-', '_')[0].ToLowerInvariant();
        var commonRules = language is "en" or "nl" or "de" or "it" or "ru" or "fr" or "es";
        var penalty = checks.Sum(check => check.Score switch { 3 => commonRules ? 3 : 4, 6 => 2, _ => 0 });
        return penalty > (commonRules ? 6 : 4) ? 30 : penalty > (commonRules ? 4 : 2) ? 60 : 90;
    }

    private static SeoAssessmentCheck Check(string code, bool passed, int otherwise = 3) =>
        SeoAssessmentCheck.Create(code, passed ? 9 : otherwise);

    private static int CountPhrase(string text, string phrase)
    {
        var target = phrase.Normalize(NormalizationForm.FormKC);
        var body = text.Normalize(NormalizationForm.FormKC);
        var wordBoundary = !Han().IsMatch(target);
        var count = 0;
        for (var from = 0; from < body.Length;)
        {
            var found = body.IndexOf(target, from, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                break;
            from = found + target.Length;
            if (!wordBoundary || (found == 0 || !char.IsLetterOrDigit(body[found - 1])) &&
                (from == body.Length || !char.IsLetterOrDigit(body[from])))
            {
                count++;
            }
        }
        return count;
    }

    private static int Units(string value) => Han().Count(value) + Words().Count(Han().Replace(value, " "));

    private sealed class BodyFacts
    {
        public List<string> Paragraphs { get; } = [];
        public int Headings { get; private set; }
        public int Links { get; private set; }

        public void Visit(IEnumerable<Block> blocks)
        {
            foreach (var block in blocks)
            {
                if (block is null || block.NeedsReview || block.Visibility is { ValueKind: System.Text.Json.JsonValueKind.False })
                    continue;
                if (block.Type is SeoStructuredBlocks.Faq or SeoStructuredBlocks.HowTo)
                {
                    if (block.Type == SeoStructuredBlocks.HowTo)
                    {
                        if (SeoText.Plain(block.GetString("heading")) is { } heading)
                        {
                            Paragraphs.Add(heading);
                            Headings++;
                        }
                        if (SeoStructuredBlocks.Description(block) is { } description)
                            Paragraphs.Add(description);
                    }
                    foreach (var item in SeoStructuredBlocks.Items(block))
                    {
                        Paragraphs.Add(item.Title);
                        Paragraphs.Add(item.Text);
                    }
                }
                else
                {
                    var content = block.Type switch
                    {
                        "core/html" or "core/freeform" => block.GetString("content") ?? block.GetString("html"),
                        "core/image" or "core/video" or "core/audio" => block.GetString("caption"),
                        "core/heading" or "core/paragraph" or "core/list-item" or "core/preformatted" or "core/verse" => block.GetString("text") ?? block.GetString("content"),
                        _ => null,
                    };
                    if (SeoText.Plain(content) is { } plain)
                    {
                        Paragraphs.Add(plain);
                        if (block.Type == "core/heading")
                            Headings++;
                        Links += LinkMarkup().Count(content!);
                    }
                }
                Visit(block.Children ?? []);
            }
        }
    }

    [GeneratedRegex(@"[\u3400-\u9fff]", RegexOptions.CultureInvariant)]
    private static partial Regex Han();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"[。！？!?]+|\.(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnds();

    [GeneratedRegex(@"<a\s+[^>]*\bhref\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkMarkup();
}
