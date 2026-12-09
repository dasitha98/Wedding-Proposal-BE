using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class MessagingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Conversation_is_paged_newest_first_with_a_cursor_for_older_history()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);
        for (var i = 1; i <= 7; i++)
        {
            (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = $"m{i}" })).AssertOk();
            await Task.Delay(5); // distinct SentAt values
        }

        var page1 = (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}?limit=3", alice)).AssertOk().Data!;
        Assert.Equal(["m5", "m6", "m7"], page1["messages"]!.AsArray().Select(m => m!["text"]!.GetValue<string>()));
        Assert.True(page1["hasMore"]!.GetValue<bool>());

        var oldest = page1["messages"]![0]!["id"]!.GetValue<string>();
        var page2 = (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}?limit=3&before={oldest}", alice)).AssertOk().Data!;
        Assert.Equal(["m2", "m3", "m4"], page2["messages"]!.AsArray().Select(m => m!["text"]!.GetValue<string>()));
        Assert.True(page2["hasMore"]!.GetValue<bool>());

        var page3 = (await _client.ApiGet(
            $"/api/messages/conversations/{bob.ProfileId}?limit=3&before={page2["messages"]![0]!["id"]}", alice)).AssertOk().Data!;
        Assert.Equal(["m1"], page3["messages"]!.AsArray().Select(m => m!["text"]!.GetValue<string>()));
        Assert.False(page3["hasMore"]!.GetValue<bool>());

        // Limits are clamped, unknown cursors rejected.
        var all = (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}?limit=100000", alice)).AssertOk().Data!;
        Assert.Equal(7, all["messages"]!.AsArray().Count);
        (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}?before={Guid.NewGuid()}", alice)).AssertError("MESSAGE_NOT_FOUND");
    }

    [Fact]
    public async Task Read_ticks_flip_when_the_other_party_opens_the_conversation()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);

        var sent = (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = "are you there?" })).AssertOk();
        Assert.False(sent.Data!["isRead"]!.GetValue<bool>());

        var aliceList = (await _client.ApiGet("/api/messages/conversations", alice)).AssertOk().Data!.AsArray().Single()!;
        Assert.True(aliceList["isLastMessageMine"]!.GetValue<bool>());
        Assert.False(aliceList["isLastMessageRead"]!.GetValue<bool>());
        Assert.Equal(1, (await _client.ApiGet("/api/messages/conversations", bob)).Data!.AsArray().Single()!["unreadCount"]!.GetValue<int>());

        // Loading older history doesn't count as reading; opening the latest page does.
        (await _client.ApiGet($"/api/messages/conversations/{alice.ProfileId}?before={sent.Data!["id"]}", bob)).AssertOk();
        Assert.False((await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}", alice)).Data!["messages"]![0]!["isRead"]!.GetValue<bool>());

        (await _client.ApiGet($"/api/messages/conversations/{alice.ProfileId}", bob)).AssertOk();

        var thread = (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}", alice)).AssertOk().Data!;
        Assert.True(thread["messages"]![0]!["isRead"]!.GetValue<bool>());
        Assert.NotNull(thread["otherPartyLastReadAt"]);
        Assert.True((await _client.ApiGet("/api/messages/conversations", alice)).Data!.AsArray().Single()!["isLastMessageRead"]!.GetValue<bool>());
        Assert.Equal(0, (await _client.ApiGet("/api/messages/conversations", bob)).Data!.AsArray().Single()!["unreadCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task Presence_reflects_recent_activity()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);

        // Bob has just made authenticated requests, so Alice sees him online.
        var profile = (await _client.ApiGet($"/api/profiles/{bob.ProfileId}", alice)).AssertOk().Data!;
        Assert.True(profile["isOnline"]!.GetValue<bool>());
        Assert.Equal("Online now", profile["lastActiveLabel"]!.GetValue<string>());

        var thread = (await _client.ApiGet($"/api/messages/conversations/{bob.ProfileId}", alice)).AssertOk().Data!;
        Assert.True(thread["isOtherPartyOnline"]!.GetValue<bool>());
        Assert.Empty(thread["messages"]!.AsArray());
    }

    [Fact]
    public async Task Seeded_profiles_that_never_signed_in_show_as_offline()
    {
        var demo = await _client.LoginAsync(ApiFactory.DemoEmail, ApiFactory.DemoPassword);
        var discover = (await _client.ApiGet("/api/discover?pageSize=100", demo)).AssertOk().Data!;
        // Seeded profiles, not accounts other tests in this class registered (all "… User").
        var id = discover["items"]!.AsArray().First(p => !p!["name"]!.GetValue<string>().EndsWith(" User"))!["id"]!.GetValue<string>();
        var profile = (await _client.ApiGet($"/api/profiles/{id}", demo)).AssertOk().Data!;
        Assert.False(profile["isOnline"]!.GetValue<bool>());
        Assert.Equal("Offline", profile["lastActiveLabel"]!.GetValue<string>());
    }

    [Fact]
    public async Task Messaging_rules_still_apply()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = "hi" })).AssertError("NOT_CONNECTED");
        await _client.ConnectAsync(alice, bob);
        (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = "   " })).AssertError("EMPTY_MESSAGE");
        (await _client.ApiPost($"/api/messages/conversations/{bob.ProfileId}", alice, new { text = new string('a', 2001) })).AssertError("MESSAGE_TOO_LONG");
    }
}
