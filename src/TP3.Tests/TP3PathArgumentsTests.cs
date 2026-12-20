using TP3.Protocol.Crud;

namespace TP3.Tests;

public class TP3PathArgumentsTests
{
    [Fact]
    public void PathSplitPreservesWhitespaceInSegments()
    {
        Assert.Equal(
            new[] { "tmp", " config ", "settings.conf" },
            TP3Path.Split("/tmp/ config /settings.conf"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/path with spaces/\"quoted\"")]
    [InlineData("/path\\with\nnewlines\r\t\u0001\u2028")]
    [InlineData("/unicode/雪😀")]
    public void EscapedPathRoundTripsAsOneArgument(string path)
    {
        var escaped = TP3PathArguments.Escape(path);
        Assert.DoesNotContain('\n', escaped);
        Assert.DoesNotContain('\r', escaped);
        Assert.Equal(new[] { path, "/target" }, TP3PathArguments.Parse($"{escaped} /target"));
    }

    [Fact]
    public void ParsesEscapedUnicodeAndControlCharacters()
    {
        Assert.Equal(new[] { "/a b\n\f\b/", "/target" },
            TP3PathArguments.Parse("\"/a\\u0020b\\n\\f\\b\\/\" /target"));
    }

    [Theory]
    [InlineData("\"/unterminated")]
    [InlineData("\"/bad\\q\"")]
    [InlineData("\"/bad\\u12xz\"")]
    [InlineData("\"/bad\nline\"")]
    [InlineData("\"/path\"suffix")]
    public void RejectsMalformedQuotedPaths(string input) =>
        Assert.Throws<ArgumentException>(() => TP3PathArguments.Parse(input));
}
