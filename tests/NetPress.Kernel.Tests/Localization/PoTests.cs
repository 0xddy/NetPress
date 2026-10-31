using NetPress.Localization.Po;

namespace NetPress.Kernel.Tests.Localization;

/// <summary>PO 文件的读写与复数规则：头部与注释归位、复数条目、往返确定、格式错误带行号、各语言选形。</summary>
public sealed class PoTests
{
    /// <summary>一份带头部、注释、出处、标志、上下文、续行与转义的 PO。</summary>
    private const string Sample = """
        # 译者的话
        #, fuzzy
        msgid ""
        msgstr ""
        "Project-Id-Version: NetPress\n"
        "Language: zh-Hans\n"
        "Plural-Forms: nplurals=1; plural=0;\n"
        "Content-Type: text/plain; charset=UTF-8\n"

        #. 按钮上的字
        #: src/A.razor:3 src/B.razor:9
        #: src/C.razor:1
        #, fuzzy, csharp-format
        #| msgid "旧原文"
        msgctxt "按钮"
        msgid "保存"
        msgstr "Save"

        msgid "多"
        "行"
        msgstr "Multi"
        "line"

        msgid "转义 \"引号\"\t与 \\ 和 \q"
        msgstr ""

        #~ msgid "过时的"
        #~ msgstr "obsolete"
        """;

    [Fact]
    public void 解析头部与注释出处标志上下文_续行拼接转义还原_过时条目忽略()
    {
        var catalog = PoParser.Parse(Sample);

        // —— 步骤：头部进 Headers，不进 Entries；Plural-Forms 生效 ——
        Assert.Equal(4, catalog.Headers.Count);
        Assert.Equal("Project-Id-Version", catalog.Headers[0].Key);
        Assert.Equal("NetPress", catalog.Headers[0].Value);
        Assert.Equal("zh-Hans", catalog.Header("language"));
        Assert.Equal("text/plain; charset=UTF-8", catalog.Header("Content-Type"));
        Assert.Null(catalog.Header("X-Generator"));
        Assert.Equal(1, catalog.Plural.Count);
        Assert.Equal(0, catalog.Plural.IndexOf(7));

        // —— 步骤：三条正文条目；#~ 过时条目与 #| 旧原文都不算 ——
        Assert.Equal(3, catalog.Entries.Count);

        var save = catalog.Entries[0];
        Assert.Equal("按钮", save.Context);
        Assert.Equal("保存", save.Id);
        Assert.Null(save.PluralId);
        Assert.Equal(["Save"], save.Translations);
        Assert.Equal(["src/A.razor:3", "src/B.razor:9", "src/C.razor:1"], save.References);
        Assert.Equal(["按钮上的字"], save.ExtractedComments);
        Assert.Equal(["fuzzy", "csharp-format"], save.Flags);
        Assert.True(save.IsFuzzy);
        Assert.False(save.IsTranslated);
        Assert.Equal("按钮\u0004保存", save.Key);
        Assert.True(catalog.TryGet("按钮", "保存", out var found));
        Assert.Same(save, found);
        Assert.False(catalog.TryGet(null, "保存", out _));

        // —— 步骤：续行拼接 ——
        Assert.Equal("多行", catalog.Entries[1].Id);
        Assert.Equal(["Multiline"], catalog.Entries[1].Translations);
        Assert.True(catalog.Entries[1].IsTranslated);

        // —— 步骤：转义还原；\q 这类未知转义保留后面那个字符 ——
        Assert.Equal("转义 \"引号\"\t与 \\ 和 q", catalog.Entries[2].Id);
        Assert.Equal([""], catalog.Entries[2].Translations);
        Assert.False(catalog.Entries[2].IsTranslated);
    }

    [Fact]
    public void 解析复数条目与没有译文的条目_条目之间不空行也认_BOM与CRLF都认()
    {
        const string text = """
            msgid ""
            msgstr ""
            "Plural-Forms: nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);\n"

            msgid "%d 项"
            msgid_plural "%d 项"
            msgstr[0] "%d item"
            msgstr[1] "%d items"
            msgstr[2] "%d itemsss"
            msgid "紧跟着的下一条"
            msgstr "next"
            #. 没有译文
            msgid "未翻译"
            """;

        var catalog = PoParser.Parse(text);

        Assert.Equal(3, catalog.Entries.Count);
        var plural = catalog.Entries[0];
        Assert.Equal("%d 项", plural.PluralId);
        Assert.Equal(["%d item", "%d items", "%d itemsss"], plural.Translations);
        Assert.Equal(3, catalog.Plural.Count);
        Assert.Equal(0, catalog.Plural.IndexOf(21));
        Assert.Equal(1, catalog.Plural.IndexOf(22));
        Assert.Equal(2, catalog.Plural.IndexOf(11));

        // 没有空行也要认下一条
        Assert.Equal("紧跟着的下一条", catalog.Entries[1].Id);
        Assert.Equal(["next"], catalog.Entries[1].Translations);

        // 没有 msgstr 的条目：Translations 为空
        Assert.Equal("未翻译", catalog.Entries[2].Id);
        Assert.Empty(catalog.Entries[2].Translations);
        Assert.Equal(["没有译文"], catalog.Entries[2].ExtractedComments);

        // BOM、CRLF、没有头部条目：复数规则取 gettext 缺省
        var crlf = PoParser.Parse("﻿msgid \"a\"\r\nmsgstr \"b\"\r\n");
        Assert.Empty(crlf.Headers);
        Assert.Equal("a", Assert.Single(crlf.Entries).Id);
        Assert.Equal(2, crlf.Plural.Count);
    }

    [Fact]
    public void 写出头部与条目_不折行多行写法_两次一字不差且能解析回来()
    {
        var catalog = new PoCatalog(
            [new("Project-Id-Version", "NetPress 1.0"), new("Plural-Forms", "nplurals=2; plural=(n != 1);")],
            [
                new PoEntry
                {
                    Context = "菜单",
                    Id = "标题",
                    Translations = ["Title"],
                    References = ["src/A.razor:1", "src/B.razor:2"],
                    Flags = ["fuzzy", "csharp-format"],
                    TranslatorComments = ["译者说"],
                    ExtractedComments = ["给译者"],
                },
                new PoEntry { Id = "%d 条", PluralId = "%d 条", Translations = ["%d item", "%d items"] },
                new PoEntry { Id = "第一行\n第二行", Translations = ["First\nSecond\n"] },
                new PoEntry { Id = "待译", PluralId = "待译们" },
            ]);

        const string expected = """
            msgid ""
            msgstr ""
            "Project-Id-Version: NetPress 1.0\n"
            "Plural-Forms: nplurals=2; plural=(n != 1);\n"

            # 译者说
            #. 给译者
            #: src/A.razor:1
            #: src/B.razor:2
            #, fuzzy, csharp-format
            msgctxt "菜单"
            msgid "标题"
            msgstr "Title"

            msgid "%d 条"
            msgid_plural "%d 条"
            msgstr[0] "%d item"
            msgstr[1] "%d items"

            msgid ""
            "第一行\n"
            "第二行"
            msgstr ""
            "First\n"
            "Second\n"

            msgid "待译"
            msgid_plural "待译们"
            msgstr[0] ""
            msgstr[1] ""
            """;

        var text = PoWriter.Write(catalog);

        Assert.Equal(expected + "\n", text);
        Assert.Equal(text, PoWriter.Write(catalog));
        Assert.False(text.Contains('\r', StringComparison.Ordinal));

        // —— 步骤：往返 ——
        var again = PoParser.Parse(text);
        Assert.Equal(catalog.Headers, again.Headers);
        Assert.Equal(catalog.Entries.Count, again.Entries.Count);
        for (var index = 0; index < catalog.Entries.Count; index++)
        {
            var left = catalog.Entries[index];
            var right = again.Entries[index];
            Assert.Equal(left.Context, right.Context);
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.PluralId, right.PluralId);
            Assert.Equal(left.References, right.References);
            Assert.Equal(left.ExtractedComments, right.ExtractedComments);
            Assert.Equal(left.TranslatorComments, right.TranslatorComments);
            Assert.Equal(left.Flags, right.Flags);
        }

        Assert.Equal(["Title"], again.Entries[0].Translations);
        Assert.Equal(["%d item", "%d items"], again.Entries[1].Translations);
        Assert.Equal(["First\nSecond\n"], again.Entries[2].Translations);
        Assert.Equal(["", ""], again.Entries[3].Translations);
        Assert.Equal(PoWriter.Write(catalog), PoWriter.Write(again));
        Assert.Equal("msgid \"\"\nmsgstr \"\"\n", PoWriter.Write(PoCatalog.Empty));
    }

    [Fact]
    public void 格式有误时抛PoFormatException并报出行号()
    {
        Assert.Equal(1, Throws("msgid \"没闭合\nmsgstr \"x\"\n").Line);
        Assert.Equal(1, Throws("msgstr \"没有原文\"\n").Line);
        Assert.Equal(1, Throws("\"没有关键字的续行\"\n").Line);
        Assert.Equal(3, Throws("msgid \"a\"\nmsgstr \"x\"\nmsgid_plural \"b\"\n").Line);
        Assert.Equal(4, Throws("msgid \"a\"\nmsgid_plural \"b\"\nmsgstr[0] \"x\"\nmsgstr[2] \"y\"\n").Line);
        Assert.Equal(3, Throws("msgid \"a\"\nmsgid_plural \"b\"\nmsgstr \"x\"\n").Line);
        Assert.Equal(4, Throws("msgid \"a\"\nmsgstr \"x\"\n\nmsgfoo \"c\"\n").Line);
        Assert.Equal(2, Throws("msgid \"a\"\nmsgstr 没有引号\n").Line);
        Assert.Equal(2, Throws("msgid \"a\"\nmsgstr \"x\" 多余内容\n").Line);

        static PoFormatException Throws(string text) => Assert.Throws<PoFormatException>(() => PoParser.Parse(text));
    }

    [Fact]
    public void 复数规则按各语言选形_写法不对时抛异常()
    {
        // 缺省（gettext）
        Assert.Equal(2, PluralRule.Default.Count);
        Assert.Equal(0, PluralRule.Default.IndexOf(1));
        Assert.Equal(1, PluralRule.Default.IndexOf(0));

        var english = PluralRule.Parse("nplurals=2; plural=(n != 1);");
        Assert.Equal(2, english.Count);
        Assert.Equal("(n != 1)", english.Expression);
        Assert.Equal([1, 0, 1, 1], Forms(english, 0, 1, 2, 11));

        var chinese = PluralRule.Parse("nplurals=1; plural=0;");
        Assert.Equal(1, chinese.Count);
        Assert.Equal([0, 0, 0], Forms(chinese, 0, 1, 99));

        var french = PluralRule.Parse("nplurals=2; plural=(n > 1);");
        Assert.Equal([0, 0, 1], Forms(french, 0, 1, 2));

        var russian = PluralRule.Parse("nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);");
        Assert.Equal(3, russian.Count);
        Assert.Equal([0, 1, 2, 2, 0, 1], Forms(russian, 1, 2, 5, 11, 21, 22));

        var arabic = PluralRule.Parse("nplurals=6; plural=(n==0 ? 0 : n==1 ? 1 : n==2 ? 2 : n%100>=3 && n%100<=10 ? 3 : n%100>=11 ? 4 : 5);");
        Assert.Equal(6, arabic.Count);
        Assert.Equal([0, 1, 2, 3, 4, 5], Forms(arabic, 0, 1, 2, 3, 11, 100));

        // 空白宽松、末尾分号可无、一元 !、负数按绝对值算、结果夹在 [0, Count - 1]
        var loose = PluralRule.Parse("  nplurals = 2 ;  plural = !(n == 1)  ");
        Assert.Equal([0, 1, 1], Forms(loose, 1, 2, -2));
        Assert.Equal(1, PluralRule.Parse("nplurals=2; plural=n+5;").IndexOf(3));

        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=0; plural=0;"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("plural=0;"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=(n != 1;"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=n != 1);"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=n @ 1;"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=;"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=n != 1; 多余"));
        Assert.Throws<PoFormatException>(() => PluralRule.Parse("nplurals=2; plural=nn != 1;"));

        static int[] Forms(PluralRule rule, params long[] counts) => [.. counts.Select(rule.IndexOf)];
    }
}
