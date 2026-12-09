using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Tests.Infrastructure;

/// Where the real Postgres server comes from: the WP_TEST_POSTGRES environment variable, or
/// else the API project's own user-secrets (ConnectionStrings:DefaultConnection). Neither
/// exists in CI, so the Postgres tests are skipped there rather than failing the deploy.
public static class PostgresTestServer
{
    private const string ApiUserSecretsId = "f7080e9a-871c-499c-953d-cd8e754ef9fe";

    public static readonly string? AdminConnectionString = Resolve();

    private static string? Resolve()
    {
        var fromEnv = Environment.GetEnvironmentVariable("WP_TEST_POSTGRES");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        var config = new ConfigurationBuilder().AddUserSecrets(ApiUserSecretsId).Build();
        var fromSecrets = config.GetConnectionString("DefaultConnection");
        return string.IsNullOrWhiteSpace(fromSecrets) ? null : fromSecrets;
    }
}

/// A [Fact] that only runs when a real Postgres server is configured (see PostgresTestServer).
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (PostgresTestServer.AdminConnectionString is null)
        {
            Skip = "No Postgres configured (set WP_TEST_POSTGRES or the API's user-secrets connection string).";
        }
    }
}

/// Boots the real API against a real Postgres server, in a brand-new scratch database
/// (wp_authtest_*) that is created and migrated with the app's own EF migrations before the
/// host starts and dropped again afterwards. The server's existing databases — including the
/// one the app normally uses — are never read or written; only CREATE/DROP DATABASE run
/// against the maintenance connection.
public class PostgresApiFactory : ApiFactory, IAsyncLifetime
{
    private readonly string _databaseName = $"wp_authtest_{Guid.NewGuid():N}"[..28];

    public string ConnectionString { get; private set; } = string.Empty;

    public FakeGoogleOidcClient Google { get; } = new();

    public async Task InitializeAsync()
    {
        var admin = PostgresTestServer.AdminConnectionString;
        if (admin is null) return;

        await using (var conn = new NpgsqlConnection(admin))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = _databaseName }.ConnectionString;

        // The app only applies migrations to the in-memory DB, and it seeds roles at startup
        // (which needs the tables), so migrate before the host is ever built.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options;
        await using var db = new AppDbContext(options);
        await db.Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();

        var admin = PostgresTestServer.AdminConnectionString;
        if (admin is null || ConnectionString.Length == 0) return;

        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.UseSetting("UseInMemoryDatabase", "false");
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Google:AllowedRedirectUris:0", "weddingproposal://auth/google");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGoogleOidcClient>();
            services.AddSingleton<IGoogleOidcClient>(Google);
        });
    }

    /// Runs a query straight against the scratch database (to inspect what was stored).
    public async Task<T?> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }
}

/// Stands in for Google: the test decides which identity an authorization code resolves to.
public class FakeGoogleOidcClient : IGoogleOidcClient
{
    private readonly ConcurrentDictionary<string, GoogleIdentity> _codes = new();

    public string IssueCode(GoogleIdentity identity)
    {
        var code = $"code-{Guid.NewGuid():N}";
        _codes[code] = identity;
        return code;
    }

    public Task<GoogleIdentity> AuthenticateAsync(
        string code, string codeVerifier, string redirectUri, string expectedNonce, CancellationToken cancellationToken) =>
        _codes.TryRemove(code, out var identity)
            ? Task.FromResult(identity)
            : throw new GoogleOidcException("unknown code");
}
