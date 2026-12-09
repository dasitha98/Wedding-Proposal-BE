using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class AdminAuditTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Admin_changes_are_audited_with_passwords_redacted()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var email = $"audited-{Guid.NewGuid():N}@example.test";

        var created = (await _client.ApiPost("/api/admin/users", admin, new
        {
            firstName = "Audit", lastName = "Target", email, password = "SuperSecret99",
        })).AssertOk();
        var userId = created.Data!["id"]!.GetValue<string>();
        (await _client.ApiPut($"/api/admin/users/{userId}", admin, new { isLockedOut = true })).AssertOk();
        (await _client.ApiDelete($"/api/admin/users/{userId}", admin)).AssertOk();

        var logs = (await _client.ApiGet($"/api/admin/audit-logs?search={email}", admin)).AssertOk().Data!["items"]!.AsArray();
        var actions = logs.Select(l => l!["action"]!.GetValue<string>()).ToList();
        Assert.Equal(["AdminUsers.Delete", "AdminUsers.Update", "AdminUsers.Create"], actions); // newest first

        Assert.All(logs, l =>
        {
            Assert.Equal(ApiFactory.AdminEmail, l!["actorEmail"]!.GetValue<string>());
            Assert.Equal(userId, l["entityId"]!.GetValue<string>());
            Assert.Equal(email, l["targetLabel"]!.GetValue<string>()); // even for the delete
        });

        var createDetails = logs.Last()!["details"]!.GetValue<string>();
        Assert.DoesNotContain("SuperSecret99", createDetails);
        Assert.Contains("[redacted]", createDetails);
    }

    [Fact]
    public async Task Failed_and_read_only_admin_calls_are_not_audited()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var before = (await _client.ApiGet("/api/admin/audit-logs?pageSize=100", admin)).AssertOk().Data!["totalCount"]!.GetValue<int>();

        (await _client.ApiGet("/api/admin/users", admin)).AssertOk();
        (await _client.ApiDelete($"/api/admin/users/{Guid.NewGuid()}", admin)).AssertError("USER_NOT_FOUND");
        (await _client.ApiPut($"/api/admin/users/{Guid.NewGuid()}", admin, new { roles = new[] { "Nope" } })).AssertError("USER_NOT_FOUND");

        var after = (await _client.ApiGet("/api/admin/audit-logs?pageSize=100", admin)).AssertOk().Data!["totalCount"]!.GetValue<int>();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Report_reviews_are_audited()
    {
        var alice = await _client.RegisterAsync(factory, "Alice");
        var bob = await _client.RegisterAsync(factory, "Bob");
        var report = (await _client.ApiPost("/api/reports", alice, new { profileId = bob.ProfileId, reason = "spam" })).AssertOk();
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

        (await _client.ApiPut($"/api/admin/reports/{report.Data!["id"]}", admin, new { status = "dismissed", note = "Not spam" })).AssertOk();

        var log = (await _client.ApiGet("/api/admin/audit-logs?search=AdminReports", admin)).AssertOk().Data!["items"]!.AsArray().First()!;
        Assert.Equal("AdminReports.Update", log["action"]!.GetValue<string>());
        Assert.Equal("Report on Bob User", log["targetLabel"]!.GetValue<string>());
        Assert.Contains("dismissed", log["details"]!.GetValue<string>());
    }
}
