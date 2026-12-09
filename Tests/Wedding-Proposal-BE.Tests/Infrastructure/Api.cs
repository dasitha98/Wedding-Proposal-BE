using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Wedding_Proposal_BE.Tests.Infrastructure;

/// A parsed ApiResponse envelope: { success, data, error, errorCode }.
public record ApiResult(HttpStatusCode Status, JsonNode? Body)
{
    public bool Success => Body?["success"]?.GetValue<bool>() == true;
    public JsonNode? Data => Body?["data"];
    public string? ErrorCode => Body?["errorCode"]?.GetValue<string>();
    public string? Error => Body?["error"]?.GetValue<string>();

    public ApiResult AssertOk()
    {
        Assert.True(Status == HttpStatusCode.OK && Success, $"Expected success, got {(int)Status} {ErrorCode}: {Error}");
        return this;
    }

    public ApiResult AssertError(string errorCode)
    {
        Assert.False(Success, $"Expected {errorCode}, but the call succeeded");
        Assert.Equal(errorCode, ErrorCode);
        return this;
    }
}

/// A signed-in (or anonymous) caller.
public class TestUser
{
    public required Guid UserId { get; init; }
    public required string Email { get; init; }
    public required string Password { get; init; }
    public required string AccessToken { get; set; }
    public required string RefreshToken { get; set; }
    public Guid ProfileId { get; set; }
}

public static class Api
{
    public static async Task<ApiResult> SendAsync(this HttpClient client, HttpMethod method, string path, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonNode? json = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try { json = JsonNode.Parse(text); } catch { /* non-JSON body (e.g. 429) */ }
        }

        return new ApiResult(response.StatusCode, json);
    }

    public static Task<ApiResult> ApiGet(this HttpClient c, string path, TestUser? as_ = null) => c.SendAsync(HttpMethod.Get, path, as_?.AccessToken);
    public static Task<ApiResult> ApiPost(this HttpClient c, string path, TestUser? as_ = null, object? body = null) => c.SendAsync(HttpMethod.Post, path, as_?.AccessToken, body ?? new { });
    public static Task<ApiResult> ApiPut(this HttpClient c, string path, TestUser? as_ = null, object? body = null) => c.SendAsync(HttpMethod.Put, path, as_?.AccessToken, body ?? new { });
    public static Task<ApiResult> ApiDelete(this HttpClient c, string path, TestUser? as_ = null) => c.SendAsync(HttpMethod.Delete, path, as_?.AccessToken);

    public static async Task<TestUser> LoginAsync(this HttpClient client, string email, string password)
    {
        var result = (await client.ApiPost("/api/auth/login", body: new { email, password })).AssertOk();
        var user = new TestUser
        {
            UserId = Guid.Parse(result.Data!["user"]!["id"]!.GetValue<string>()),
            Email = email,
            Password = password,
            AccessToken = result.Data!["accessToken"]!.GetValue<string>(),
            RefreshToken = result.Data!["refreshToken"]!.GetValue<string>(),
        };
        var me = await client.ApiGet("/api/profiles/me", user);
        if (me.Success) user.ProfileId = Guid.Parse(me.Data!["id"]!.GetValue<string>());
        return user;
    }

    /// Registers a brand-new account through the real OTP flow and gives it a valid profile.
    public static async Task<TestUser> RegisterAsync(this HttpClient client, ApiFactory factory, string firstName = "Test", string? email = null, bool paid = false)
    {
        var user = await RegisterUnpaidAsync(client, factory, firstName, email);
        if (paid)
        {
            await client.SetPaidAsync(user, true);
        }

        return user;
    }

    /// Paid (Gold) membership is granted by an admin — there is no self-service payment yet.
    public static async Task SetPaidAsync(this HttpClient client, TestUser user, bool paid)
    {
        var admin = await client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        (await client.ApiPut($"/api/admin/profiles/{user.ProfileId}", admin, new { isGold = paid })).AssertOk();
    }

    private static async Task<TestUser> RegisterUnpaidAsync(HttpClient client, ApiFactory factory, string firstName, string? email)
    {
        email ??= $"user-{Guid.NewGuid():N}@example.test";
        const string password = "Secret123";

        (await client.ApiPost("/api/auth/register", body: new { firstName, lastName = "User", email, password })).AssertOk();
        var code = await factory.Emails.WaitForCodeAsync(email, "confirm your email");
        Assert.False(string.IsNullOrEmpty(code), "No registration code was emailed");
        (await client.ApiPost("/api/auth/register/verify", body: new { email, code })).AssertOk();

        var user = await client.LoginAsync(email, password);
        // A real date of birth so the profile shows up in Discover's default 18–65 range.
        var updated = (await client.ApiPut("/api/profiles/me", user, new
        {
            firstName,
            lastName = "User",
            dateOfBirth = DateTime.UtcNow.AddYears(-28).ToString("yyyy-MM-dd"),
        })).AssertOk();
        user.ProfileId = Guid.Parse(updated.Data!["id"]!.GetValue<string>());
        return user;
    }

    /// a sends b a connection request and b accepts it.
    public static async Task ConnectAsync(this HttpClient client, TestUser a, TestUser b)
    {
        (await client.ApiPost($"/api/profiles/{b.ProfileId}/requests", a)).AssertOk();
        var received = (await client.ApiGet("/api/profiles/requests/received", b)).AssertOk();
        var requestId = received.Data!.AsArray()
            .First(r => r!["otherParty"]!["id"]!.GetValue<string>() == a.ProfileId.ToString())!["requestId"]!.GetValue<string>();
        (await client.ApiPost($"/api/profiles/requests/{requestId}/accept", b)).AssertOk();
    }
}
