using System.Text.Json;
using NetPress.Cli.Commands;

namespace NetPress.Cli.Tests;

public sealed class ParseFieldsTests
{
    [Fact]
    public void 字段参数按JSON或纯文本解析()
    {
        var fields = ContentCommands.ParseFields(["n=12", "d=1.5", "b=true", "s=二楼报告厅", "q=\"引号\"", "a=[1, 2]", "o={\"type\":\"post\",\"id\":1}", "t=2026-11-01T19:00:00+08:00", "e=", "eq=a=b"]);

        Assert.Equal(JsonValueKind.Number, fields["n"].ValueKind);
        Assert.Equal(12, fields["n"].GetInt32());
        Assert.Equal(1.5m, fields["d"].GetDecimal());
        Assert.True(fields["b"].GetBoolean());
        Assert.Equal("二楼报告厅", fields["s"].GetString());
        Assert.Equal("引号", fields["q"].GetString());
        Assert.Equal("[1, 2]", fields["a"].GetRawText());
        Assert.Equal("post", fields["o"].GetProperty("type").GetString());
        Assert.Equal("2026-11-01T19:00:00+08:00", fields["t"].GetString());
        Assert.Equal("", fields["e"].GetString());
        Assert.Equal("a=b", fields["eq"].GetString());
        Assert.Equal(10, fields.Count);
    }

    [Theory]
    [InlineData("novalue")]
    [InlineData("=1")]
    public void 字段参数缺名字或等号报错(string pair)
    {
        var ex = Assert.Throws<ArgumentException>(() => ContentCommands.ParseFields([pair]));
        Assert.Contains("name=value", ex.Message, StringComparison.Ordinal);
    }
}
