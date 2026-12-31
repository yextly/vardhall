namespace Yextly.Vardhall.Collector.Tests;

public sealed class PlainTextWriterTests
{
    [Theory]
    [InlineData(false, "a?[31m?b c d e??\ue000ü")]
    [InlineData(true, "a?[31m\tb?c\nd\r\ne??\ue000ü")]
    public void NoControlCharacterStays(bool keepsLines, string expected)
    {
        const string Text = "a\u001b[31m\tb\rc\nd\r\ne\u007f\u009b\ue000ü";
        using var target = new StringWriter();
        using var writer = new PlainTextWriter(target, keepsLines);

        writer.Write(Text);
        writer.WriteLine(Text);
        writer.WriteLine($"{Text}");
        writer.WriteLine((object)Text);

        var line = expected + Environment.NewLine;
        Assert.Equal(expected + line + line + line, target.ToString());
    }

    /// <summary>The base class writes many things one character at a time, also the end of a line.</summary>
    [Fact]
    public void SingleCharactersAndEmptyLinesAreWrittenToo()
    {
        using var target = new StringWriter();
        using var writer = new PlainTextWriter(target, keepsLines: false);

        writer.Write('\u001b');
        writer.WriteLine();
        writer.WriteLine((string?)null);
        writer.Write(['a', '\u001b']);

        Assert.Equal($"?{Environment.NewLine}{Environment.NewLine}a?", target.ToString());
    }
}
