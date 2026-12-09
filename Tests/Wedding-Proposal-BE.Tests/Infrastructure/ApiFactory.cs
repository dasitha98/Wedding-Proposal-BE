using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wedding_Proposal_BE.Features.Notification.EmailNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.SmsNotification.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;

namespace Wedding_Proposal_BE.Tests.Infrastructure;

/// Boots the real API in-process against its own in-memory database, with email and object
/// storage replaced by in-memory fakes. Nothing here touches a real database, SendPulse or
/// DigitalOcean — no user-secrets are loaded because the environment is "Testing".
/// One instance per test class (IClassFixture), so classes never see each other's data.
public class ApiFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@example.test";
    public const string AdminPassword = "AdminPass123";
    public const string DemoEmail = "demo@wedproposal.app";
    public const string DemoPassword = "Password123";

    public CapturingEmailSender Emails { get; } = new();
    public CapturingSmsSender Sms { get; } = new();

    /// Lower this before the host starts (first CreateClient) to test the auth rate limit.
    public int AuthPermitLimit { get; set; } = 100_000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        // UseSetting (host configuration) rather than ConfigureAppConfiguration: Program reads
        // several of these before builder.Build(), which only host settings are visible to.
        builder.UseSetting("UseInMemoryDatabase", "true");
        builder.UseSetting("InMemoryDatabaseName", $"tests-{Guid.NewGuid():N}");
        builder.UseSetting("Jwt:SigningKey", "integration-test-signing-key-long-enough-for-hmac-sha256-0123456789");
        builder.UseSetting("RateLimiting:AuthPermitLimit", AuthPermitLimit.ToString());
        builder.UseSetting("AdminSeed:Email", AdminEmail);
        builder.UseSetting("AdminSeed:Password", AdminPassword);
        builder.UseSetting("SendPulse:ClientId", "fake");
        builder.UseSetting("SendPulse:ClientSecret", "fake");
        builder.UseSetting("SendPulse:FromEmail", "noreply@example.test");
        builder.UseSetting("DigitalOceanSpaces:ServiceUrl", "http://127.0.0.1:1");
        builder.UseSetting("DigitalOceanSpaces:BucketName", "test");
        builder.UseSetting("DigitalOceanSpaces:CdnBaseUrl", "https://cdn.example.test");
        builder.UseSetting("DigitalOceanSpaces:AccessKey", "fake");
        builder.UseSetting("DigitalOceanSpaces:SecretKey", "fake");
        builder.UseSetting("Google:ClientId", "fake-client-id");
        builder.UseSetting("Google:ClientSecret", "fake-secret");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            services.RemoveAll<ISmsSender>();
            services.AddSingleton<ISmsSender>(Sms);
            services.RemoveAll<IObjectStorageService>();
            services.AddSingleton<IObjectStorageService, FakeObjectStorage>();
        });
    }
}

public record SentEmail(string To, string Subject, string TextBody);

public class CapturingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<SentEmail> _sent = new();

    public IReadOnlyList<SentEmail> Sent => _sent.ToList();

    public Task SendAsync(string toEmail, string subject, string textBody, string? htmlBody = null)
    {
        _sent.Enqueue(new SentEmail(toEmail, subject, textBody));
        return Task.CompletedTask;
    }

    /// The latest code mailed to this address, waiting briefly because some codes (password
    /// reset) are sent in the background after the response.
    public async Task<string?> WaitForCodeAsync(string email, string subjectContains, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        do
        {
            var mail = _sent.LastOrDefault(m =>
                m.To.Equals(email, StringComparison.OrdinalIgnoreCase) &&
                m.Subject.Contains(subjectContains, StringComparison.OrdinalIgnoreCase));
            if (mail is not null)
            {
                return Regex.Match(mail.TextBody, @"Your code: (\d{6})").Groups[1].Value;
            }

            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);

        return null;
    }

    public int CountTo(string email) => _sent.Count(m => m.To.Equals(email, StringComparison.OrdinalIgnoreCase));
}

public class FakeObjectStorage : IObjectStorageService
{
    public Task<string> UploadAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default) =>
        Task.FromResult($"https://cdn.example.test/{key}");

    public Task UploadPrivateAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public string GetTemporaryUrl(string key, TimeSpan lifetime) => $"https://private.example.test/{key}?signed=1";
}

public record SentSms(string PhoneNumber, string Message);

public class CapturingSmsSender : ISmsSender
{
    private readonly ConcurrentQueue<SentSms> _sent = new();

    public IReadOnlyList<SentSms> Sent => _sent.ToList();

    public Task SendAsync(string phoneNumber, string message)
    {
        _sent.Enqueue(new SentSms(phoneNumber, message));
        return Task.CompletedTask;
    }

    public IReadOnlyList<string> To(string phoneNumber) =>
        _sent.Where(s => s.PhoneNumber == phoneNumber).Select(s => s.Message).ToList();
}
