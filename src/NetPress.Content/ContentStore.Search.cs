using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Contents;

public sealed partial class ContentStore
{
    private static readonly HashSet<string> SearchStopWords = new(
        "about,an,are,as,at,be,by,com,for,from,how,in,is,it,of,on,or,that,the,this,to,was,what,when,where,who,will,with,www".Split(','),
        StringComparer.OrdinalIgnoreCase);

    private sealed record SearchTerm(string Pattern, bool Excluded);

    private sealed record SearchTerms(SearchTerm[] Terms, bool MultipleTokens, string? PhrasePattern);

    [GeneratedRegex("\".*?(\"|$)|[^\\t \",+]+", RegexOptions.CultureInvariant)]
    private static partial Regex SearchTokens();

    private static SearchTerms? ParseBodySearch(ContentQuery query)
    {
        if (!query.SearchBody || string.IsNullOrWhiteSpace(query.Search))
            return null;

        var sentence = query.Search.ReplaceLineEndings("").Trim();
        var tokens = SearchTokens().Matches(sentence);
        var words = tokens.Select(static token => token.Value.StartsWith('"') && token.Value.EndsWith('"')
                ? token.Value.Trim('"', '\'')
                : token.Value.Trim('"', '\'', ' '))
            .Where(static word => word.Length > 0 && word != "0" && (word.Length != 1 || !char.IsAsciiLetter(word[0]) && word[0] != '-'))
            .Where(static word => !SearchStopWords.Contains(word))
            .Take(10)
            .ToArray();
        if (words.Length is 0 or > 9)
            words = [sentence];

        var terms = words.Select(static word => word.StartsWith('-')
            ? new SearchTerm(SearchPattern(word[1..]), true)
            : new SearchTerm(SearchPattern(word), false)).ToArray();
        return new SearchTerms(terms, tokens.Count > 1, terms.Any(static term => term.Excluded) ? null : SearchPattern(sentence));
    }

    private static string SearchPattern(string text) => "%" + EscapeLike(text.ToLowerInvariant()) + "%";

    private IQueryable<IContentRow> ApplyBodySearch(IQueryable<IContentRow> rows, SearchTerms search, VisitorScope? visitor)
    {
        if (visitor is null)
            rows = rows.Where(static row => EF.Property<string?>(row, nameof(ContentRecord.Password)) == null);
        foreach (var term in search.Terms)
        {
            var body = MatchingBodies(term.Pattern);
            var text = SearchCondition(ExcerptMatches(term.Pattern), row => body.Any(id => id == row.Id));
            var match = SearchCondition(TitleMatches(term.Pattern), GuardSearchText(text, visitor));
            rows = rows.Where(term.Excluded
                ? Expression.Lambda<Func<IContentRow, bool>>(Expression.Not(match.Body), match.Parameters)
                : match);
        }

        return rows;
    }

    private static Expression<Func<IContentRow, bool>> TitleMatches(string pattern) =>
        row => EF.Functions.Like(ContentSearchFunctions.Fold(row.Title)!, pattern, "\\");

    private static Expression<Func<IContentRow, bool>> ExcerptMatches(string pattern) =>
        row => row.Excerpt != null && EF.Functions.Like(ContentSearchFunctions.Fold(row.Excerpt)!, pattern, "\\");

    private static Expression<Func<IContentRow, bool>> GuardSearchText(Expression<Func<IContentRow, bool>> match, VisitorScope? visitor)
    {
        if (visitor is null)
            return match;

        var password = visitor.Password;
        Expression<Func<IContentRow, bool>> allowed = row => EF.Property<string?>(row, nameof(ContentRecord.Password)) == null ||
            password != null && EF.Property<string?>(row, nameof(ContentRecord.Password)) == password;
        return Expression.Lambda<Func<IContentRow, bool>>(
            Expression.AndAlso(new ParameterReplacer(allowed.Parameters[0], match.Parameters[0]).Visit(allowed.Body), match.Body),
            match.Parameters);
    }

    private static Expression<Func<IContentRow, bool>> SearchCondition(
        params Expression<Func<IContentRow, bool>>[] predicates)
    {
        var parameter = predicates[0].Parameters[0];
        var body = predicates.Skip(1).Aggregate(predicates[0].Body,
            (left, right) => Expression.OrElse(left, new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body)));
        return Expression.Lambda<Func<IContentRow, bool>>(body, parameter);
    }

    private Expression<Func<IContentRow, int>> SearchRank(SearchTerms search, VisitorScope? visitor)
    {
        var row = Expression.Parameter(typeof(IContentRow), "row");
        var titles = search.Terms.Where(static term => !term.Excluded)
            .Select(term => Predicate(TitleMatches(term.Pattern))).ToArray();
        Expression rank = Expression.Constant(6);
        if (search.MultipleTokens && search.PhrasePattern is { } phrase)
        {
            var body = MatchingBodies(phrase);
            Rank(Predicate(GuardSearchText(value => body.Any(id => id == value.Id), visitor)), 5);
            Rank(Predicate(GuardSearchText(ExcerptMatches(phrase), visitor)), 4);
        }

        if (titles.Length is > 0 and < 7)
        {
            if (titles.Length > 1)
                Rank(titles.Aggregate(Expression.OrElse), 3);
            Rank(titles.Aggregate(Expression.AndAlso), 2);
        }

        if (search.MultipleTokens && search.PhrasePattern is { } titlePhrase)
            Rank(Predicate(TitleMatches(titlePhrase)), 1);

        return Expression.Lambda<Func<IContentRow, int>>(rank, row);

        Expression Predicate(Expression<Func<IContentRow, bool>> predicate) =>
            new ParameterReplacer(predicate.Parameters[0], row).Visit(predicate.Body);

        void Rank(Expression predicate, int value) =>
            rank = Expression.Condition(predicate, Expression.Constant(value), rank);
    }

    // 只读区块中的内容属性。数据库会解码 JSON 字符串，并在排序与分页前完成匹配。
    private IQueryable<long> MatchingBodies(string pattern) =>
        _db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite"
            ? _db.Database.SqlQuery<long>($"""
                SELECT c.id AS "Value" FROM contents AS c
                WHERE EXISTS (
                    SELECT 1 FROM json_tree(c.body) AS field
                    WHERE field.type = 'text' AND field.path LIKE '$.blocks%.attrs'
                      AND field.key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
                      AND np_search_fold(field.atom) LIKE {pattern} ESCAPE '\'
                )
                """)
            : _db.Database.SqlQuery<long>($"""
                SELECT c.id AS "Value" FROM contents AS c
                WHERE EXISTS (
                    SELECT 1 FROM jsonb_path_query(c.body, 'strict $.blocks.** ? (@.type() == "object" && @.attrs.type() == "object").attrs', jsonb_build_object(), true) AS node(attrs)
                    CROSS JOIN LATERAL jsonb_each_text(node.attrs) AS field(key, value)
                    WHERE field.key IN ('text', 'content', 'html', 'alt', 'caption', 'title', 'description', 'citation', 'source', 'label', 'summary')
                      AND jsonb_typeof(node.attrs -> field.key) = 'string'
                      AND lower(field.value) LIKE {pattern} ESCAPE '\'
                )
                """);
}
