using Intropy.BusinessIncidentService.Utils;

namespace Intropy.BusinessIncidentService.Test.Utils;

public class SourceParserTests
{
    [Theory]
    [InlineData("urn:cust1:customers-mdc-extractors-fno", "cust1", "customers-mdc-extractors-fno")]
    [InlineData("urn:a:b", "a", "b")]
    public void Parse_CorrectSource_KeepsCustomerAndComponent(string source, string customer, string component)
    {
        Assert.Equal(new ParsedSource(customer, component), SourceParser.Parse(source));
    }

    [Fact]
    public void Parse_SameComponentForTwoCustomers_TellsThemApart()
    {
        Assert.NotEqual(
            SourceParser.Parse("urn:maxbo:message-broker"),
            SourceParser.Parse("urn:karlsson:message-broker"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-urn-customer")]
    [InlineData("urn:no-customer")]
    [InlineData("urn::component")]
    [InlineData("urn:customer:")]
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
