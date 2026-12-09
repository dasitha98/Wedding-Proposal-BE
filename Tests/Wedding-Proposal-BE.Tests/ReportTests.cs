using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class ReportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Reporting_a_message_reaches_the_admin_queue_and_admin_can_suspend()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        await _client.ConnectAsync(alice, bob);
        var sent = (await _client.ApiPost($"/api/messages/conversations/{alice.ProfileId}", bob, new { text = "rude message" })).AssertOk();
        var messageId = sent.Data!["id"]!.GetValue<string>();

        var report = (await _client.ApiPost("/api/reports", alice, new
        {
            profileId = bob.ProfileId, reason = "harassment", details = "Keeps sending this", messageId, block = true,
        })).AssertOk();
        Assert.True(report.Data!["blocked"]!.GetValue<bool>());
        Assert.Equal("open", report.Data!["status"]!.GetValue<string>());

        // Report-and-block also blocked Bob.
        Assert.Single((await _client.ApiGet("/api/blocks", alice)).AssertOk().Data!.AsArray());

        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var queue = (await _client.ApiGet("/api/admin/reports?status=open", admin)).AssertOk();
        var item = queue.Data!["items"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == report.Data!["id"]!.GetValue<string>())!;
        Assert.Equal("rude message", item["messageText"]!.GetValue<string>());
        Assert.Equal(bob.Email, item["reportedEmail"]!.GetValue<string>());
        Assert.Equal("harassment", item["reason"]!.GetValue<string>());

        var reviewed = (await _client.ApiPut($"/api/admin/reports/{item["id"]}", admin, new
        {
            status = "resolved", note = "Suspended", suspendUser = true,
        })).AssertOk();
        Assert.Equal("resolved", reviewed.Data!["status"]!.GetValue<string>());
        Assert.True(reviewed.Data!["reportedIsLockedOut"]!.GetValue<bool>());

        // Suspension really locks Bob out, including his existing session.
        Assert.False((await _client.ApiPost("/api/auth/login", body: new { email = bob.Email, password = bob.Password })).Success);
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = bob.RefreshToken })).Success);

        Assert.DoesNotContain((await _client.ApiGet("/api/admin/reports?status=open", admin)).AssertOk().Data!["items"]!.AsArray(),
            r => r!["id"]!.GetValue<string>() == item["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Report_validation()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        var bob = await _client.RegisterAsync(factory, "Bob", paid: true);
        var carol = await _client.RegisterAsync(factory, "Carol", paid: true);
        await _client.ConnectAsync(bob, carol);
        var bobToCarol = (await _client.ApiPost($"/api/messages/conversations/{carol.ProfileId}", bob, new { text = "private" })).AssertOk();

        (await _client.ApiPost("/api/reports", alice, new { profileId = alice.ProfileId, reason = "spam" })).AssertError("INVALID_TARGET");
        (await _client.ApiPost("/api/reports", alice, new { profileId = Guid.NewGuid(), reason = "spam" })).AssertError("PROFILE_NOT_FOUND");
        (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "other" })).AssertError("VALIDATION_ERROR");
        (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "spam", details = new string('x', 1001) })).AssertError("VALIDATION_ERROR");
        // A message from someone else's conversation can't be attached (or read) through a report.
        (await _client.ApiPost("/api/reports", alice, new
        {
            profileId = bob.ProfileId, reason = "spam", messageId = bobToCarol.Data!["id"]!.GetValue<string>(),
        })).AssertError("MESSAGE_NOT_FOUND");

        // Reporting the same thing twice while open returns the same report.
        var first = (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "fakeProfile" })).AssertOk();
        var second = (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "fakeProfile" })).AssertOk();
        Assert.Equal(first.Data!["id"]!.GetValue<string>(), second.Data!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Regular_users_cannot_use_the_admin_report_endpoints()
    {
        var alice = await _client.RegisterAsync(factory, "Alice", paid: true);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await _client.ApiGet("/api/admin/reports", alice)).Status);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await _client.ApiGet("/api/admin/audit-logs", alice)).Status);
    }
}
