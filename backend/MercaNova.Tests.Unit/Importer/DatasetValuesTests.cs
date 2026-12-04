using MercaNova.Api.Importer;

namespace MercaNova.Tests.Unit.Importer;

public class DatasetValuesTests
{
    [Theory]
    [InlineData("None")]
    [InlineData(" none ")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void NormalizeSpecText_EmptyOrNone_ReturnsNullMeaningNoData(string? value)
    {
        var normalized = DatasetValues.NormalizeSpecText(value);

        Assert.Null(normalized);
    }

    [Theory]
    [InlineData("IPX4", "IPX4")]
    [InlineData(" RGB ", "RGB")]
    [InlineData("No", "No")]
    public void NormalizeSpecText_RealValue_KeepsItTrimmed(string value, string expected)
    {
        var normalized = DatasetValues.NormalizeSpecText(value);

        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void SplitList_SemicolonSeparated_ReturnsTrimmedItems()
    {
        var items = DatasetValues.SplitList("office work; programming;  ;multitasking");

        Assert.Equal(["office work", "programming", "multitasking"], items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SplitList_Empty_ReturnsEmptyList(string? value)
    {
        var items = DatasetValues.SplitList(value);

        Assert.Empty(items);
    }
}
