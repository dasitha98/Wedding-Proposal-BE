using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Tests;

public class ProfileValidatorTests
{
    private static readonly DateOnly Adult = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-30));

    [Theory]
    [InlineData("https://cdn.example.test/a.jpg", true)]
    [InlineData("http://example.test/a.jpg", true)]
    [InlineData("/uploads/a.jpg", true)]
    [InlineData("//evil.example/a.jpg", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:image/png;base64,AAAA", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("", false)]
    public void Photo_uris(string uri, bool valid) =>
        Assert.Equal(valid, ProfileValidator.Validate(photoUris: [uri]) is null);

    [Fact]
    public void Names_ages_and_counts()
    {
        Assert.Null(ProfileValidator.Validate("Ann", "", Adult, [], 2));
        Assert.NotNull(ProfileValidator.Validate(firstName: " "));
        Assert.NotNull(ProfileValidator.Validate(firstName: new string('a', 51)));
        Assert.NotNull(ProfileValidator.Validate(lastName: new string('a', 51)));
        Assert.NotNull(ProfileValidator.Validate(dateOfBirth: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-17))));
        Assert.NotNull(ProfileValidator.Validate(dateOfBirth: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-101))));
        Assert.NotNull(ProfileValidator.Validate(photoUris: Enumerable.Repeat("/a.jpg", 11)));
        Assert.NotNull(ProfileValidator.Validate(siblingCount: 31));
    }
}

public class PresenceTests
{
    [Fact]
    public void Labels()
    {
        var now = DateTime.UtcNow;
        Assert.Equal("Offline", Presence.Label(null));
        Assert.Equal("Online now", Presence.Label(now.AddMinutes(-2)));
        Assert.Equal("Active 20m ago", Presence.Label(now.AddMinutes(-20)));
        Assert.Equal("Active 3h ago", Presence.Label(now.AddHours(-3)));
        Assert.Equal("Active 2d ago", Presence.Label(now.AddDays(-2)));
        Assert.Equal("Active over a month ago", Presence.Label(now.AddDays(-45)));
        Assert.True(Presence.IsOnline(now.AddMinutes(-4)));
        Assert.False(Presence.IsOnline(now.AddMinutes(-6)));
        Assert.False(Presence.IsOnline(null));
    }
}
