using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class AccountDeletionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Deleting_your_account_requires_the_password_and_removes_everything()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);
        (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = "hello" })).AssertOk();
        (await _client.ApiPost($"/api/profiles/{alice.ProfileId}/favourite", bob)).AssertOk();

        Assert.True((await _client.ApiGet("/api/users/me", alice)).AssertOk().Data!["hasPassword"]!.GetValue<bool>());
        (await _client.ApiPost("/api/users/me/delete", alice, new { })).AssertError("PASSWORD_REQUIRED");
        (await _client.ApiPost("/api/users/me/delete", alice, new { password = "wrong-password" })).AssertError("INVALID_PASSWORD");
        (await _client.ApiPost("/api/users/me/delete", alice, new { password = alice.Password })).AssertOk();

        // The account is gone: no login, no refresh.
        Assert.False((await _client.ApiPost("/api/auth/login", body: new { email = alice.Email, password = alice.Password })).Success);
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = alice.RefreshToken })).Success);

        // And so is everything that referenced it, from Bob's side.
        (await _client.ApiGet($"/api/profiles/{alice.ProfileId}", bob)).AssertError("PROFILE_NOT_FOUND");
        Assert.Empty((await _client.ApiGet("/api/messages/conversations", bob)).AssertOk().Data!.AsArray());
        Assert.Empty((await _client.ApiGet("/api/profiles/favourites", bob)).AssertOk().Data!.AsArray());
        Assert.Empty((await _client.ApiGet("/api/profiles/requests/sent", bob)).AssertOk().Data!.AsArray());
        var discover = (await _client.ApiGet("/api/discover?pageSize=100", bob)).AssertOk();
        Assert.DoesNotContain(discover.Data!["items"]!.AsArray(), p => p!["id"]!.GetValue<string>() == alice.ProfileId.ToString());

        // The email can be registered again.
        await _client.RegisterAsync(factory, "Alice", alice.Email);
    }

    [Fact]
    public async Task Deleting_requires_authentication()
    {
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await _client.ApiPost("/api/users/me/delete", body: new { password = "x" })).Status);
    }

    [Fact]
    public async Task Reports_against_a_deleted_user_stay_in_the_admin_queue()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        var report = (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "scam" })).AssertOk();
        (await _client.ApiPost("/api/users/me/delete", bob, new { password = bob.Password })).AssertOk();

        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var dto = (await _client.ApiGet($"/api/admin/reports/{report.Data!["id"]}", admin)).AssertOk().Data!;
        Assert.False(dto["reportedAccountExists"]!.GetValue<bool>());
        Assert.Equal("Bob User", dto["reportedName"]!.GetValue<string>());
    }
}
