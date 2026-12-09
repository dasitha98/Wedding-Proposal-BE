using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

/// Security tests for authentication and authorization, run against a real Postgres database
/// (a scratch database created and dropped by PostgresApiFactory), so provider behaviour that
/// the in-memory DB hides — concurrent updates, case sensitivity, real constraints — is
/// exercised too. Each test states the secure behaviour; see the auth audit for the findings.
public class AuthSecurityTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private const string SigningKey = "integration-test-signing-key-long-enough-for-hmac-sha256-0123456789";
    private const string Issuer = "WeddingProposalApi";
    private const string Audience = "WeddingProposalClient";

    private readonly HttpClient _client = factory.CreateClient();

    // ---------------------------------------------------------------- endpoint coverage

    [PostgresFact]
    public async Task Anonymous_callers_get_401_from_every_protected_endpoint()
    {
        var failures = new List<string>();
        foreach (var (method, path, multipart) in ProtectedEndpoints(adminOnly: false))
        {
            var status = await SendRawAsync(method, path, token: null, multipart);
            if (status != HttpStatusCode.Unauthorized) failures.Add($"{method} {path} -> {(int)status}");
        }

        Assert.True(failures.Count == 0, "Reachable without a token:\n" + string.Join("\n", failures));
    }

    [PostgresFact]
    public async Task Regular_users_get_403_from_every_admin_endpoint()
    {
        var user = await _client.RegisterAsync(factory, "Plain");
        var failures = new List<string>();
        foreach (var (method, path, multipart) in ProtectedEndpoints(adminOnly: true))
        {
            var status = await SendRawAsync(method, path, user.AccessToken, multipart);
            if (status != HttpStatusCode.Forbidden) failures.Add($"{method} {path} -> {(int)status}");
        }

        Assert.True(failures.Count == 0, "Admin endpoints reachable by a regular user:\n" + string.Join("\n", failures));
    }

    [PostgresFact]
    public async Task Forged_expired_and_misused_tokens_are_rejected()
    {
        var user = await _client.RegisterAsync(factory, "Forgery");
        var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()), new Claim("sub", user.UserId.ToString()) };

        var wrongKey = Jwt(claims, "a-completely-different-signing-key-that-is-long-enough-0123456789", Audience, DateTime.UtcNow.AddMinutes(5));
        var expired = Jwt(claims, SigningKey, Audience, DateTime.UtcNow.AddMinutes(-1), notBefore: DateTime.UtcNow.AddMinutes(-10));
        var wrongAudience = Jwt(claims, SigningKey, "SomeOtherApp", DateTime.UtcNow.AddMinutes(5));
        var unsigned = UnsignedJwt(user.UserId);

        // A password-reset token is signed with the same key; it must never work as a session.
        (await _client.ApiPost("/api/auth/password-reset/request", body: new { email = user.Email })).AssertOk();
        var code = await factory.Emails.WaitForCodeAsync(user.Email, "password reset");
        var resetToken = (await _client.ApiPost("/api/auth/password-reset/verify", body: new { email = user.Email, code }))
            .AssertOk().Data!["resetToken"]!.GetValue<string>();

        foreach (var (name, token) in new[] { ("wrong key", wrongKey), ("expired", expired), ("wrong audience", wrongAudience), ("alg=none", unsigned), ("reset token", resetToken), ("garbage", "a.b.c") })
        {
            var result = await _client.SendAsync(HttpMethod.Get, "/api/users/me", token);
            Assert.True(result.Status == HttpStatusCode.Unauthorized, $"{name} token was accepted ({(int)result.Status})");
        }
    }

    // ---------------------------------------------------------------- session invalidation

    [PostgresFact]
    public async Task Changing_the_password_ends_every_other_session_and_old_access_tokens()
    {
        var user = await _client.RegisterAsync(factory, "Changer");
        var otherDevice = await _client.LoginAsync(user.Email, user.Password);

        var changed = (await _client.ApiPost("/api/auth/change-password", user, new { currentPassword = user.Password, newPassword = "Changed-Pass-456" })).AssertOk();

        // The device that changed the password gets a fresh session back and keeps working.
        var newAccess = changed.Data?["accessToken"]?.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(newAccess), "change-password should return a fresh session for the caller");
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(HttpMethod.Get, "/api/users/me", newAccess)).Status);

        // Everything issued before the change is dead.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/users/me", user)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/users/me", otherDevice)).Status);
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = otherDevice.RefreshToken })).AssertError("INVALID_REFRESH_TOKEN");
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertError("INVALID_REFRESH_TOKEN");
    }

    [PostgresFact]
    public async Task Suspending_a_user_ends_their_existing_session_immediately()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var user = await _client.RegisterAsync(factory, "Suspended");

        (await _client.ApiPut($"/api/admin/users/{user.UserId}", admin, new { isLockedOut = true })).AssertOk();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/users/me", user)).Status);
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertError("INVALID_REFRESH_TOKEN");
    }

    [PostgresFact]
    public async Task A_deleted_accounts_access_token_stops_working()
    {
        var user = await _client.RegisterAsync(factory, "Deleted");
        (await _client.ApiPost("/api/users/me/delete", user, new { password = user.Password })).AssertOk();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/users/me", user)).Status);
        // Must not be able to recreate data under the deleted user id either.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiPut("/api/profiles/me", user, new { firstName = "Ghost" })).Status);
    }

    [PostgresFact]
    public async Task A_demoted_admin_loses_admin_access_immediately()
    {
        var superAdmin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var deputy = await CreateUserAsAsync(superAdmin, ["Admin"]);
        (await _client.ApiGet("/api/admin/users", deputy)).AssertOk();

        (await _client.ApiPut($"/api/admin/users/{deputy.UserId}", superAdmin, new { roles = new[] { "User" } })).AssertOk();

        var after = await _client.ApiGet("/api/admin/users", deputy);
        Assert.True(after.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"Demoted admin still got {(int)after.Status}");
    }

    // ---------------------------------------------------------------- refresh tokens

    [PostgresFact]
    public async Task Refresh_tokens_are_stored_hashed_not_in_plain_text()
    {
        var user = await _client.RegisterAsync(factory, "Hashed");
        var plainRows = await factory.ScalarAsync<long>("SELECT count(*) FROM \"RefreshTokens\" WHERE \"Token\" = @t", ("t", user.RefreshToken));
        Assert.Equal(0, plainRows);

        // ...and the session still works through the hash.
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertOk();
    }

    [PostgresFact]
    public async Task Concurrent_refreshes_with_one_token_only_succeed_once()
    {
        var user = await _client.RegisterAsync(factory, "Racer");

        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })));

        Assert.Equal(1, attempts.Count(a => a.Success));
    }

    [PostgresFact]
    public async Task Replaying_an_old_rotated_refresh_token_revokes_the_whole_session()
    {
        var user = await _client.RegisterAsync(factory, "Replay");
        var rotated = (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertOk();
        var current = rotated.Data!["refreshToken"]!.GetValue<string>();

        // Age the rotation past the short grace period that absorbs benign client races.
        await factory.ScalarAsync<int>(
            "UPDATE \"RefreshTokens\" SET \"RevokedAt\" = now() - interval '10 minutes' WHERE \"UserId\" = @u AND \"RevokedAt\" IS NOT NULL",
            ("u", user.UserId));

        // An attacker replays the stolen, already-rotated token...
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertError("INVALID_REFRESH_TOKEN");
        // ...which must also kill the legitimate holder's current token (theft signal).
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = current })).AssertError("INVALID_REFRESH_TOKEN");
    }

    // ---------------------------------------------------------------- password guessing

    [PostgresFact]
    public async Task Repeated_wrong_passwords_lock_sign_in_but_not_existing_sessions()
    {
        var user = await _client.RegisterAsync(factory, "Guessed");

        for (var i = 0; i < 5; i++)
        {
            (await _client.ApiPost("/api/auth/login", body: new { email = user.Email, password = $"wrong-{i}-password" })).AssertError("INVALID_CREDENTIALS");
        }

        // Even the right password is refused for now...
        (await _client.ApiPost("/api/auth/login", body: new { email = user.Email, password = user.Password })).AssertError("TOO_MANY_ATTEMPTS");

        // ...but the owner's existing session is not punished for someone else's guessing.
        (await _client.ApiGet("/api/users/me", user)).AssertOk();
        (await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).AssertOk();
    }

    [PostgresFact]
    public async Task A_suspension_is_only_revealed_to_someone_who_knows_the_password()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var user = await _client.RegisterAsync(factory, "Quiet");
        (await _client.ApiPut($"/api/admin/users/{user.UserId}", admin, new { isLockedOut = true })).AssertOk();

        (await _client.ApiPost("/api/auth/login", body: new { email = user.Email, password = "not-the-password" })).AssertError("INVALID_CREDENTIALS");
        (await _client.ApiPost("/api/auth/login", body: new { email = user.Email, password = user.Password })).AssertError("ACCOUNT_LOCKED");

        // Wrong guesses must not shorten a permanent suspension into a 15-minute lockout.
        var stillSuspended = (await _client.ApiGet($"/api/admin/users/{user.UserId}", admin)).AssertOk();
        Assert.True(stillSuspended.Data!["isLockedOut"]!.GetValue<bool>());
        var lockoutEnd = await factory.ScalarAsync<DateTime>("SELECT \"LockoutEnd\" FROM \"Users\" WHERE \"Id\" = @u", ("u", user.UserId));
        Assert.True(lockoutEnd > DateTime.UtcNow.AddYears(50), $"Suspension was shortened to {lockoutEnd:O}");
    }

    [PostgresFact]
    public async Task Guessing_the_current_password_with_a_stolen_token_is_throttled()
    {
        var user = await _client.RegisterAsync(factory, "Stolen");

        for (var i = 0; i < 5; i++)
        {
            (await _client.ApiPost("/api/auth/change-password", user, new { currentPassword = $"guess-{i}-guess", newPassword = "Attacker-Pass-1" })).AssertError("CHANGE_PASSWORD_FAILED");
        }

        var final = await _client.ApiPost("/api/auth/change-password", user, new { currentPassword = user.Password, newPassword = "Attacker-Pass-1" });
        final.AssertError("TOO_MANY_ATTEMPTS");
    }

    [PostgresFact]
    public async Task Weak_and_oversized_passwords_are_rejected()
    {
        var email = $"weak-{Guid.NewGuid():N}@example.test";
        (await _client.ApiPost("/api/auth/register", body: new { firstName = "W", lastName = "P", email, password = "short7!" })).AssertError("REGISTRATION_FAILED");

        var huge = await _client.ApiPost("/api/auth/register", body: new { firstName = "W", lastName = "P", email, password = new string('x', 5000) });
        Assert.Equal(HttpStatusCode.BadRequest, huge.Status);
    }

    [PostgresFact]
    public async Task Email_lookups_are_case_insensitive_on_postgres()
    {
        var user = await _client.RegisterAsync(factory, "Casey");
        await _client.LoginAsync(user.Email.ToUpperInvariant(), user.Password);

        // And the upper-cased address can't be registered as a second account.
        (await _client.ApiPost("/api/auth/register", body: new { firstName = "Dup", lastName = "U", email = user.Email.ToUpperInvariant(), password = "Another-Pass-9" }))
            .AssertError("EMAIL_IN_USE");
    }

    // ---------------------------------------------------------------- account takeover paths

    [PostgresFact]
    public async Task Changing_the_email_requires_the_current_password()
    {
        var user = await _client.RegisterAsync(factory, "Mover");
        var target = $"moved-{Guid.NewGuid():N}@example.test";

        (await _client.ApiPut("/api/auth/account", user, new { firstName = "Mover", lastName = "User", email = target })).AssertError("PASSWORD_REQUIRED");
        (await _client.ApiPut("/api/auth/account", user, new { firstName = "Mover", lastName = "User", email = target, currentPassword = "wrong-password" })).AssertError("INVALID_PASSWORD");

        // Name-only edits still need no password.
        (await _client.ApiPut("/api/auth/account", user, new { firstName = "Renamed", lastName = "User", email = user.Email })).AssertOk();

        (await _client.ApiPut("/api/auth/account", user, new { firstName = "Renamed", lastName = "User", email = target, currentPassword = user.Password })).AssertOk();
    }

    [PostgresFact]
    public async Task Registering_cannot_overwrite_the_password_of_an_account_that_is_in_use()
    {
        // A real user changes their email; the new address is unverified until they confirm it.
        var victim = await _client.RegisterAsync(factory, "Victim");
        var newEmail = $"victim-new-{Guid.NewGuid():N}@example.test";
        (await _client.ApiPut("/api/auth/account", victim, new { firstName = "Victim", lastName = "User", email = newEmail, currentPassword = victim.Password })).AssertOk();

        // Someone else "signs up" with that address — that must not reset the victim's password.
        (await _client.ApiPost("/api/auth/register", body: new { firstName = "Evil", lastName = "X", email = newEmail, password = "Attackers-Pass-1" })).AssertError("EMAIL_IN_USE");

        var passwordStillWorks = await _client.ApiPost("/api/auth/login", body: new { email = newEmail, password = victim.Password });
        Assert.NotEqual("INVALID_CREDENTIALS", passwordStillWorks.ErrorCode);
    }

    [PostgresFact]
    public async Task Google_sign_in_into_a_squatted_unverified_account_removes_the_squatters_password()
    {
        // Attacker pre-registers the victim's address and never verifies it.
        var victimEmail = $"victim-{Guid.NewGuid():N}@gmail.test";
        (await _client.ApiPost("/api/auth/register", body: new { firstName = "Squat", lastName = "Ter", email = victimEmail, password = "Squatters-Pass-1" })).AssertOk();

        // The real owner later signs in with Google, which proves they own the address.
        var session = await GoogleSignInAsync(new GoogleIdentity($"sub-{Guid.NewGuid():N}", victimEmail, true, "Real Owner", null));
        session.AssertOk();

        // The attacker's password must not open the now-verified account.
        (await _client.ApiPost("/api/auth/login", body: new { email = victimEmail, password = "Squatters-Pass-1" })).AssertError("INVALID_CREDENTIALS");
    }

    [PostgresFact]
    public async Task Google_sign_in_is_refused_for_suspended_accounts()
    {
        var admin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var subject = $"sub-{Guid.NewGuid():N}";
        var email = $"g-{Guid.NewGuid():N}@gmail.test";
        var first = (await GoogleSignInAsync(new GoogleIdentity(subject, email, true, "G User", null))).AssertOk();
        var userId = first.Data!["user"]!["id"]!.GetValue<string>();

        (await _client.ApiPut($"/api/admin/users/{userId}", admin, new { isLockedOut = true })).AssertOk();

        (await GoogleSignInAsync(new GoogleIdentity(subject, email, true, "G User", null))).AssertError("ACCOUNT_LOCKED");
    }

    [PostgresFact]
    public async Task Google_identity_with_an_unverified_email_never_links_to_an_existing_account()
    {
        var user = await _client.RegisterAsync(factory, "Owner");
        (await GoogleSignInAsync(new GoogleIdentity($"sub-{Guid.NewGuid():N}", user.Email, false, "Imposter", null))).AssertError("EMAIL_IN_USE");
    }

    [PostgresFact]
    public async Task Google_start_rejects_redirect_uris_that_are_not_allow_listed()
    {
        (await _client.ApiPost("/api/auth/google/start", body: new { redirectUri = "https://evil.example/steal" })).AssertError("INVALID_REDIRECT_URI");
        (await _client.ApiPost("/api/auth/google/start", body: new { redirectUri = "weddingproposal://auth/google.evil" })).AssertError("INVALID_REDIRECT_URI");
        (await _client.ApiPost("/api/auth/google/callback", body: new { code = "x", state = "never-issued" })).AssertError("INVALID_STATE");
    }

    // ---------------------------------------------------------------- admin privilege boundaries

    [PostgresFact]
    public async Task A_plain_admin_cannot_escalate_or_touch_higher_privileged_accounts()
    {
        var superAdmin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var deputy = await CreateUserAsAsync(superAdmin, ["Admin"]);
        var regular = await _client.RegisterAsync(factory, "Regular");

        // No self-promotion, no minting new admins.
        (await _client.ApiPut($"/api/admin/users/{deputy.UserId}", deputy, new { roles = new[] { "Admin", "SuperAdmin" } })).AssertError("FORBIDDEN");
        (await _client.ApiPut($"/api/admin/users/{regular.UserId}", deputy, new { roles = new[] { "User", "Admin" } })).AssertError("FORBIDDEN");
        (await _client.ApiPost("/api/admin/users", deputy, new { firstName = "Minted", lastName = "A", email = $"m-{Guid.NewGuid():N}@example.test", password = "Minted-Pass-1", roles = new[] { "SuperAdmin" } })).AssertError("FORBIDDEN");

        // No suspending, editing, or deleting the super admin.
        (await _client.ApiPut($"/api/admin/users/{superAdmin.UserId}", deputy, new { isLockedOut = true })).AssertError("FORBIDDEN");
        (await _client.ApiPut($"/api/admin/users/{superAdmin.UserId}", deputy, new { email = $"hijack-{Guid.NewGuid():N}@example.test" })).AssertError("FORBIDDEN");
        (await _client.ApiDelete($"/api/admin/users/{superAdmin.UserId}", deputy)).AssertError("FORBIDDEN");

        // Ordinary moderation still works.
        (await _client.ApiPut($"/api/admin/users/{regular.UserId}", deputy, new { isLockedOut = true })).AssertOk();

        // The super admin is still intact.
        (await _client.ApiGet("/api/admin/users", superAdmin)).AssertOk();
    }

    [PostgresFact]
    public async Task Admins_cannot_lock_delete_or_demote_themselves()
    {
        var superAdmin = await _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

        (await _client.ApiPut($"/api/admin/users/{superAdmin.UserId}", superAdmin, new { isLockedOut = true })).AssertError("FORBIDDEN");
        (await _client.ApiPut($"/api/admin/users/{superAdmin.UserId}", superAdmin, new { roles = new[] { "User" } })).AssertError("FORBIDDEN");
        (await _client.ApiDelete($"/api/admin/users/{superAdmin.UserId}", superAdmin)).AssertError("FORBIDDEN");
        (await _client.ApiGet("/api/admin/users", superAdmin)).AssertOk();
    }

    // ---------------------------------------------------------------- transport / surface

    [PostgresFact]
    public async Task Cross_origin_requests_never_get_credentialed_cors()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/login");
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        using var response = await _client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"), "Any origin may make credentialed requests");
    }

    [PostgresFact]
    public async Task The_openapi_document_is_not_published_outside_development()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<HttpStatusCode> SendRawAsync(HttpMethod method, string path, string? token, bool multipart)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (multipart)
        {
            request.Content = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "x.jpg" } };
        }
        else if (method != HttpMethod.Get && method != HttpMethod.Delete)
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    private IEnumerable<(HttpMethod Method, string Path, bool Multipart)> ProtectedEndpoints(bool adminOnly)
    {
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            if (authorize.Count == 0) continue;
            if (adminOnly && !authorize.Any(a => a.Roles?.Contains("Admin") == true)) continue;

            var path = "/" + Regex.Replace(endpoint.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]+\}", Guid.NewGuid().ToString());
            // Endpoints that only accept multipart (photo upload) would answer 415 to JSON
            // before authorization runs, which proves nothing — send them a form instead.
            var multipart = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IAcceptsMetadata>()?.ContentTypes
                .Any(c => c.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)) == true;
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                yield return (new HttpMethod(method), path, multipart);
            }
        }
    }

    private async Task<TestUser> CreateUserAsAsync(TestUser admin, string[] roles)
    {
        var email = $"staff-{Guid.NewGuid():N}@example.test";
        const string password = "Staff-Pass-123";
        (await _client.ApiPost("/api/admin/users", admin, new { firstName = "Staff", lastName = "Member", email, password, roles })).AssertOk();
        return await _client.LoginAsync(email, password);
    }

    private async Task<ApiResult> GoogleSignInAsync(GoogleIdentity identity)
    {
        var start = (await _client.ApiPost("/api/auth/google/start", body: new { redirectUri = "weddingproposal://auth/google" })).AssertOk();
        var state = start.Data!["state"]!.GetValue<string>();
        var code = factory.Google.IssueCode(identity);
        return await _client.ApiPost("/api/auth/google/callback", body: new { code, state });
    }

    private static string Jwt(IEnumerable<Claim> claims, string key, string audience, DateTime expires, DateTime? notBefore = null)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(Issuer, audience, claims, notBefore ?? DateTime.UtcNow.AddMinutes(-1), expires, credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string UnsignedJwt(Guid userId)
    {
        static string B64(string s) => Base64UrlEncoder.Encode(s);
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var payload = $"{{\"sub\":\"{userId}\",\"http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier\":\"{userId}\",\"iss\":\"{Issuer}\",\"aud\":\"{Audience}\",\"exp\":{exp}}}";
        return $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{B64(payload)}.";
    }
}
