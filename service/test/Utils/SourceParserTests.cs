using Intropy.BusinessIncidentService.Utils;

namespace Intropy.BusinessIncidentService.Test.Utils;

public class SourceParserTests
{
    [Theory]
    [InlineData("urn:entrovia:order-importer", "order-importer")]
    [InlineData("urn:a:b", "b")]
    public void Parse_CorrectSource_ReturnsTheComponent(string source, string expected)
    {
        Assert.Equal(expected, SourceParser.Parse(source));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-urn-organization")]
    [InlineData("urn:no-organization")]
    [InlineData("urn::component")]
    [InlineData("urn:organization:")]
    [InlineData("urn:a:b:c")]
    public void Parse_InvalidSource_Throws(string source)
    {
        Assert.Throws<ArgumentException>(() => SourceParser.Parse(source));
    }

    [Fact]
    public void Parse_NullSource_Throws()
    {
        Assert.Throws<ArgumentException>(() => SourceParser.Parse((string)null!));
    }
}
