namespace MangaToolkit.Tests;

public sealed class UtilTests
{
    private static string[] Sorted(params string[] names) =>
        names.OrderBy(n => n, Util.NaturalComparer).ToArray();

    [Fact]
    public void Numbers_sort_by_value_not_by_text()
    {
        Assert.Equal(new[] { "Chapter 1.cbz", "Chapter 2.cbz", "Chapter 10.cbz" },
                     Sorted("Chapter 10.cbz", "Chapter 2.cbz", "Chapter 1.cbz"));
    }

    [Fact]
    public void Text_is_case_insensitive()
    {
        Assert.Equal(new[] { "a 1", "B 1" }, Sorted("B 1", "a 1"));
    }

    [Fact]
    public void Leading_zeros_compare_equal_and_keep_their_order()
    {
        Assert.Equal(0, Util.NaturalCompare("Ch 02", "Ch 2"));
        Assert.Equal(new[] { "Ch 02", "Ch 2" }, Sorted("Ch 02", "Ch 2"));
    }

    [Fact]
    public void Huge_numbers_do_not_overflow()
    {
        Assert.True(Util.NaturalCompare("v99999999999999999999", "v100000000000000000000") < 0);
    }

    [Fact]
    public void A_name_that_is_a_prefix_sorts_first()
    {
        Assert.True(Util.NaturalCompare("Chapter 1", "Chapter 1.5") < 0);
        Assert.True(Util.NaturalCompare("Chapter 1.5", "Chapter 2") < 0);
    }
}

public sealed class UtilTruthinessTests
{
    [Theory]
    [InlineData("null", false)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData("0.0", false)]
    [InlineData("\"\"", false)]
    [InlineData("[]", false)]
    [InlineData("{}", false)]
    [InlineData("true", true)]
    [InlineData("2", true)]
    [InlineData("\"x\"", true)]
    [InlineData("[1]", true)]
    [InlineData("{\"a\":1}", true)]
    public void Parsed_json_values(string json, bool expected)
    {
        Assert.Equal(expected, Util.IsTruthy(System.Text.Json.Nodes.JsonNode.Parse(json)));
    }

    [Fact]
    public void Values_created_in_code_behave_the_same()
    {
        Assert.False(Util.IsTruthy(System.Text.Json.Nodes.JsonValue.Create(0)));
        Assert.True(Util.IsTruthy(System.Text.Json.Nodes.JsonValue.Create(5L)));
        Assert.False(Util.IsTruthy(System.Text.Json.Nodes.JsonValue.Create("")));
        Assert.False(Util.IsTruthy(System.Text.Json.Nodes.JsonValue.Create(false)));
    }
}
