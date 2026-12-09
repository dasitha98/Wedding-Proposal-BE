using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class PasswordResetTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Unknown_and_known_emails_get_identical_answers()
    {
        var known = await _client.RegisterAsync(factory, "Known");
        var unknownEmail = $"nobody-{Guid.NewGuid():N}@example.test";

        var a = await _client.ApiPost("/api/auth/password-reset/request", body: new { email = known.Email });
        var b = await _client.ApiPost("/api/auth/password-reset/request", body: new { email = unknownEmail });
        a.AssertOk();
        b.AssertOk();
        Assert.Equal(a.Body!.ToJsonString(), b.Body!.ToJsonString());

        // The cooldown applies the same way to both.
        (await _client.ApiPost("/api/auth/password-reset/request", body: new { email = known.Email })).AssertError("OTP_COOLDOWN");
        (await _client.ApiPost("/api/auth/password-reset/request", body: new { email = unknownEmail })).AssertError("OTP_COOLDOWN");

        // So does a wrong code.
        var wrongKnown = await _client.ApiPost("/api/auth/password-reset/verify", body: new { email = known.Email, code = "000000" });
        var wrongUnknown = await _client.ApiPost("/api/auth/password-reset/verify", body: new { email = unknownEmail, code = "000000" });
        Assert.Equal(wrongKnown.ErrorCode, wrongUnknown.ErrorCode);
        Assert.Equal(wrongKnown.Error, wrongUnknown.Error);

        // Only the real account was emailed.
        Assert.NotNull(await factory.Emails.WaitForCodeAsync(known.Email, "password reset"));
        Assert.Equal(0, factory.Emails.CountTo(unknownEmail));
    }

    [Fact]
    public async Task Full_reset_flow_still_works_and_the_link_is_single_use()
    {
        var user = await _client.RegisterAsync(factory, "Resetter");
        (await _client.ApiPost("/api/auth/password-reset/request", body: new { email = user.Email })).AssertOk();
        var code = await factory.Emails.WaitForCodeAsync(user.Email, "password reset");
        Assert.NotNull(code);

        var verified = (await _client.ApiPost("/api/auth/password-reset/verify", body: new { email = user.Email, code })).AssertOk();
        var resetToken = verified.Data!["resetToken"]!.GetValue<string>();
        (await _client.ApiPost("/api/auth/password-reset/confirm", body: new { resetToken, newPassword = "BrandNew456" })).AssertOk();
        (await _client.ApiPost("/api/auth/password-reset/confirm", body: new { resetToken, newPassword = "Again789" })).AssertError("INVALID_RESET_TOKEN");

        await _client.LoginAsync(user.Email, "BrandNew456");
        // Resetting the password signs out existing sessions.
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).Success);
    }
}
