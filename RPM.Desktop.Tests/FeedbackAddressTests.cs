using RPM.Desktop.Services.Diagnostics;

namespace RPM.Desktop.Tests;

/// <summary>
/// <see cref="FeedbackService.IsAddress"/>: the server keeps a typed address only when it has this
/// shape, so the window promises an answer by email only then. The cases are the phones' cases.
/// </summary>
public class FeedbackAddressTests
{
    [Theory]
    [InlineData(" jan@example.com ")]
    [InlineData("jan.de.vries+rpm@mail.example.nl")]
    public void An_address_the_server_keeps_is_one(string typed) => Assert.True(FeedbackService.IsAddress(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("jan")]
    [InlineData("jan@example")]
    [InlineData("jan@gmailcom")]
    [InlineData("jan@example.c")]
    [InlineData("jan de@example.com")]
    [InlineData("jan@@example.com")]
    public void An_address_the_server_drops_is_not_one(string? typed) => Assert.False(FeedbackService.IsAddress(typed));

    [Fact]
    public void An_address_longer_than_254_characters_is_not_one() =>
        Assert.False(FeedbackService.IsAddress(new string('a', 243) + "@example.com"));
}
