using System.Text.Json;

namespace RPM.Fingerprint.Tests;

/// <summary>
/// <see cref="JsonNumber"/> returns null for every value that is not a number of the right size. The
/// <c>JsonElement</c> methods it wraps throw for most of these values.
/// </summary>
public class JsonNumberTests
{
    private static JsonElement Value(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"12\"")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void A_value_that_is_not_a_number_is_null(string json)
    {
        var value = Value(json);

        Assert.Null(JsonNumber.Int32(value));
        Assert.Null(JsonNumber.UInt32(value));
        Assert.Null(JsonNumber.Int64(value));
        Assert.Null(JsonNumber.Double(value));
        Assert.Null(JsonNumber.WholeInt64(value));
    }

    [Fact]
    public void A_number_is_read()
    {
        Assert.Equal(12, JsonNumber.Int32(Value("12")));
        Assert.Equal(12u, JsonNumber.UInt32(Value("12")));
        Assert.Equal(12L, JsonNumber.Int64(Value("12")));
        Assert.Equal(12.5, JsonNumber.Double(Value("12.5")));
    }

    [Theory]
    [InlineData("12.5")]
    [InlineData("-1")]
    [InlineData("4294967296")]
    public void A_number_that_does_not_fit_is_null(string json)
        => Assert.Null(JsonNumber.UInt32(Value(json)));

    [Theory]
    [InlineData("12.9", 12L)]
    [InlineData("1e3", 1000L)]
    [InlineData("-4.5", -4L)]
    public void A_whole_number_drops_the_fraction(string json, long expected)
        => Assert.Equal(expected, JsonNumber.WholeInt64(Value(json)));

    [Theory]
    [InlineData("1e19")]
    [InlineData("-1e19")]
    public void A_whole_number_too_large_for_a_long_is_null(string json)
        => Assert.Null(JsonNumber.WholeInt64(Value(json)));

    [Theory]
    [InlineData("""{ "length": null }""")]
    [InlineData("""{ "length": "200" }""")]
    [InlineData("""{ "other": 200 }""")]
    [InlineData("null")]
    [InlineData("[200]")]
    [InlineData("200")]
    public void A_property_that_is_missing_or_not_a_number_is_null(string json)
    {
        var owner = Value(json);

        Assert.Null(JsonNumber.Int32(owner, "length"));
        Assert.Null(JsonNumber.UInt32(owner, "length"));
        Assert.Null(JsonNumber.Int64(owner, "length"));
        Assert.Null(JsonNumber.Double(owner, "length"));
    }

    [Fact]
    public void A_property_that_is_a_number_is_read()
    {
        var owner = Value("""{ "length": 200 }""");

        Assert.Equal(200, JsonNumber.Int32(owner, "length"));
        Assert.Equal(200u, JsonNumber.UInt32(owner, "length"));
        Assert.Equal(200L, JsonNumber.Int64(owner, "length"));
        Assert.Equal(200.0, JsonNumber.Double(owner, "length"));
    }
}
