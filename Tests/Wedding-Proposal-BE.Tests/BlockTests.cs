using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class BlockTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Blocking_hides_each_user_from_the_other_and_ends_the_connection()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);
        (await _client.ApiPost($"/api/profiles/{bob.ProfileId}/favourite", alice)).AssertOk();
        (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = "hi" })).AssertOk();

        (await _client.ApiPost($"/api/blocks/{bob.ProfileId}", alice)).AssertOk();

        // Bob can no longer find Alice at all; Alice still sees Bob (flagged) so she can unblock.
        (await _client.ApiGet($"/api/profiles/{alice.ProfileId}", bob)).AssertError("PROFILE_NOT_FOUND");
        var aliceView = (await _client.ApiGet($"/api/profiles/{bob.ProfileId}", alice)).AssertOk();
        Assert.True(aliceView.Data!["isBlocked"]!.GetValue<bool>());
        Assert.Equal("none", aliceView.Data!["relationshipStatus"]!.GetValue<string>());

        // Discover excludes the pair in both directions.
        var bobDiscover = (await _client.ApiGet("/api/discover?pageSize=100", bob)).AssertOk();
        Assert.DoesNotContain(bobDiscover.Data!["items"]!.AsArray(), p => p!["id"]!.GetValue<string>() == alice.ProfileId.ToString());
        var aliceDiscover = (await _client.ApiGet("/api/discover?pageSize=100", alice)).AssertOk();
        Assert.DoesNotContain(aliceDiscover.Data!["items"]!.AsArray(), p => p!["id"]!.GetValue<string>() == bob.ProfileId.ToString());

        // Connection, favourite and conversation are gone for both.
        Assert.Empty((await _client.ApiGet("/api/profiles/favourites", alice)).AssertOk().Data!.AsArray());
        Assert.Empty((await _client.ApiGet("/api/messages/conversations", alice)).AssertOk().Data!.AsArray());
        Assert.Empty((await _client.ApiGet("/api/messages/conversations", bob)).AssertOk().Data!.AsArray());
        Assert.Empty((await _client.ApiGet("/api/profiles/requests/received", bob)).AssertOk().Data!.AsArray());

        // Neither side can interact. The blocked side isn't told they were blocked.
        (await _client.ApiPost($"/api/messages/conversations/{alice.ProfileId}", bob, new { text = "hello?" })).AssertError("PROFILE_UNAVAILABLE");
        (await _client.ApiPost($"/api/profiles/{alice.ProfileId}/requests", bob)).AssertError("PROFILE_UNAVAILABLE");
        (await _client.ApiPost($"/api/profiles/{bob.ProfileId}/requests", alice)).AssertError("USER_BLOCKED");
        (await _client.ApiPost($"/api/profiles/{bob.ProfileId}/favourite", alice)).AssertError("USER_BLOCKED");
        (await _client.ApiGet($"/api/messages/conversations/{alice.ProfileId}", bob)).AssertError("PROFILE_UNAVAILABLE");
    }

    [Fact]
    public async Task Blocked_list_and_unblock_restore_visibility_but_not_the_connection()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);

        (await _client.ApiPost($"/api/blocks/{bob.ProfileId}", alice)).AssertOk();
        (await _client.ApiPost($"/api/blocks/{bob.ProfileId}", alice)).AssertOk(); // idempotent

        var blocked = (await _client.ApiGet("/api/blocks", alice)).AssertOk().Data!.AsArray();
        Assert.Single(blocked);
        Assert.Equal(bob.ProfileId.ToString(), blocked[0]!["profile"]!["id"]!.GetValue<string>());

        (await _client.ApiDelete($"/api/blocks/{bob.ProfileId}", alice)).AssertOk();
        Assert.Empty((await _client.ApiGet("/api/blocks", alice)).AssertOk().Data!.AsArray());

        var bobView = (await _client.ApiGet($"/api/profiles/{alice.ProfileId}", bob)).AssertOk();
        Assert.Equal("none", bobView.Data!["relationshipStatus"]!.GetValue<string>());
        (await _client.ApiPost($"/api/messages/conversations/{alice.ProfileId}", bob, new { text = "hi" })).AssertError("NOT_CONNECTED");
    }

    [Fact]
    public async Task Blocking_does_not_reset_the_decline_limit()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);

        // Alice requests, Bob declines, Alice re-requests (pending, DeclineCount = 1).
        (await _client.ApiPost($"/api/profiles/{bob.ProfileId}/requests", alice)).AssertOk();
        var requestId = (await _client.ApiGet("/api/profiles/requests/received", bob)).Data!.AsArray()[0]!["requestId"]!.GetValue<string>();
        (await _client.ApiPost($"/api/profiles/requests/{requestId}/decline", bob)).AssertOk();
        (await _client.ApiPost($"/api/profiles/{bob.ProfileId}/requests", alice)).AssertOk();

        (await _client.ApiPost($"/api/blocks/{alice.ProfileId}", bob)).AssertOk();
        (await _client.ApiDelete($"/api/blocks/{alice.ProfileId}", bob)).AssertOk();

        var sent = (await _client.ApiGet("/api/profiles/requests/sent", alice)).AssertOk().Data!.AsArray();
        Assert.Equal("declined", sent.Single()!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cannot_block_yourself_or_a_missing_profile()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        (await _client.ApiPost($"/api/blocks/{alice.ProfileId}", alice)).AssertError("INVALID_TARGET");
        (await _client.ApiPost($"/api/blocks/{Guid.NewGuid()}", alice)).AssertError("PROFILE_NOT_FOUND");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await _client.ApiPost($"/api/blocks/{alice.ProfileId}")).Status);
    }
}
