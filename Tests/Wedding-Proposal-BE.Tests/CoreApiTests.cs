using System.Net;
using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

/// Regression coverage for the existing behaviour (auth, profiles, discover, admin) — including
/// the bugs fixed in the earlier test pass, so they can't quietly come back.
public class CoreApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Login_refresh_and_revoke()
    {
        var demo = await _client.LoginAsync(ApiFactory.DemoEmail, ApiFactory.DemoPassword);
        (await _client.ApiPost("/api/auth/login", body: new { email = ApiFactory.DemoEmail, password = "wrong" })).AssertError("INVALID_CREDENTIALS");

        var refreshed = (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = demo.RefreshToken })).AssertOk();
        var newRefresh = refreshed.Data!["refreshToken"]!.GetValue<string>();
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = demo.RefreshToken })).Success); // rotated

        (await _client.ApiPost("/api/auth/revoke", body: new { refreshToken = newRefresh })).AssertOk();
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = newRefresh })).Success);
    }

    [Fact]
    public async Task Protected_endpoints_reject_anonymous_and_garbage_tokens()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/profiles/me")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(HttpMethod.Get, "/api/profiles/me", "not-a-jwt")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/admin/users")).Status);
    }

    [Fact]
    public async Task Profile_validation_rejects_bad_input_but_accepts_client_formats()
    {
        var user = await _client.RegisterAsync(factory, "Valid");
        (await _client.ApiPut("/api/profiles/me", user, new { firstName = "  " })).AssertError("VALIDATION_ERROR");
        (await _client.ApiPut("/api/profiles/me", user, new { dateOfBirth = DateTime.UtcNow.AddYears(-10).ToString("yyyy-MM-dd") })).AssertError("VALIDATION_ERROR");
        (await _client.ApiPut("/api/profiles/me", user, new { photos = new[] { new { uri = "javascript:alert(1)", isBlurred = false } } })).AssertError("VALIDATION_ERROR");
        (await _client.ApiPut("/api/profiles/me", user, new { family = new { siblingCount = -1 } })).AssertError("VALIDATION_ERROR");

        // Root-relative photo paths (what the clients save) and an empty last name are fine.
        (await _client.ApiPut("/api/profiles/me", user, new
        {
            lastName = "",
            photos = new[] { new { uri = "/uploads/a.jpg", isBlurred = false }, new { uri = "https://cdn.example.test/b.jpg", isBlurred = true } },
        })).AssertOk();
    }

    [Fact]
    public async Task Cannot_favourite_own_profile_and_discover_clamps_input()
    {
        var user = await _client.RegisterAsync(factory, "Self");
        (await _client.ApiPost($"/api/profiles/{user.ProfileId}/favourite", user)).AssertError("INVALID_TARGET");

        var huge = (await _client.ApiGet("/api/discover?minAge=-5&maxAge=99999&page=2147483647&pageSize=100000", user)).AssertOk();
        Assert.Equal(100, huge.Data!["pageSize"]!.GetValue<int>());
    }

    [Fact]
    public async Task Admin_photo_delete_removes_only_that_photo()
    {
        var user = await _client.RegisterAsync(factory, "Photos");
        (await _client.ApiPut("/api/profiles/me", user, new
        {
            photos = new[] { new { uri = "/uploads/1.jpg", isBlurred = false }, new { uri = "/uploads/2.jpg", isBlurred = false } },
        })).AssertOk();

        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var detail = (await _client.ApiGet($"/api/admin/profiles/{user.ProfileId}", admin)).AssertOk().Data!;
        var photoId = detail["photos"]![0]!["id"]!.GetValue<string>();
        (await _client.ApiDelete($"/api/admin/profiles/{user.ProfileId}/photos/{photoId}", admin)).AssertOk();

        var after = (await _client.ApiGet($"/api/admin/profiles/{user.ProfileId}", admin)).AssertOk().Data!;
        Assert.Single(after["photos"]!.AsArray());
    }

    [Fact]
    public async Task Admin_cannot_assign_unknown_roles()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        (await _client.ApiPost("/api/admin/users", admin, new
        {
            firstName = "Role", lastName = "Test", email = $"role-{Guid.NewGuid():N}@example.test", password = "Secret123", roles = new[] { "Wizard" },
        })).AssertError("INVALID_ROLE");
    }
}

/// Separate host with the production-like limit of 5 auth calls per minute.
public class RateLimitTests : IClassFixture<RateLimitTests.LimitedFactory>
{
    public class LimitedFactory : ApiFactory
    {
        public LimitedFactory() => AuthPermitLimit = 5;
    }

    private readonly HttpClient _client;

    public RateLimitTests(LimitedFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task Login_is_limited_per_client()
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 7; i++)
        {
            statuses.Add((await _client.ApiPost("/api/auth/login", body: new { email = "x@example.test", password = "nope" })).Status);
        }

        Assert.All(statuses.Take(5), s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        Assert.All(statuses.Skip(5), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
    }
}
