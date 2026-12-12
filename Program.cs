using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Admin;
using Wedding_Proposal_BE.Features.Advertisements;
using Wedding_Proposal_BE.Features.Auth;
using Wedding_Proposal_BE.Features.Discover;
using Wedding_Proposal_BE.Features.Messages;
using Wedding_Proposal_BE.Features.Notification;
using Wedding_Proposal_BE.Features.Profiles;
using Wedding_Proposal_BE.Features.Safety;
using Wedding_Proposal_BE.Features.Subscriptions;
using Wedding_Proposal_BE.Features.Users;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;
using Wedding_Proposal_BE.Shared.Middleware;

var builder = WebApplication.CreateBuilder(args);

// Data
// Falls back to an in-memory database when no real connection string is configured yet, so
// the API is runnable end-to-end before Postgres is set up. Set ConnectionStrings:
// DefaultConnection (appsettings.Development.json) to switch to real Postgres — data in the
// in-memory DB does not persist across restarts and migrations are not applied to it.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
// "UseInMemoryDatabase" (appsettings.Development.json) lets you force the in-memory DB even
// when a real connection string is already configured (e.g. via user-secrets) but Postgres
// itself isn't up yet. Remove/set it to false once your Postgres database exists.
var useInMemoryDatabase = builder.Configuration.GetValue<bool>("UseInMemoryDatabase")
    || string.IsNullOrWhiteSpace(connectionString);

builder.Services.AddDbContext<AppDbContext>(options =>
{
    if (useInMemoryDatabase)
    {
        // Overridable so each integration-test host gets its own isolated database.
        options.UseInMemoryDatabase(builder.Configuration["InMemoryDatabaseName"] ?? "WeddingProposalDev");
    }
    else
    {
        options.UseNpgsql(connectionString);
    }
});

// Identity
builder.Services
    .AddIdentityCore<ApplicationUser>(options =>
    {
        // Length over composition rules (NIST 800-63B). Lockout counts wrong passwords at
        // sign-in, change-password and email change (see SessionService/PasswordService).
        options.Password.RequiredLength = Wedding_Proposal_BE.Features.Auth.Application.DTOs.PasswordLimits.MinLength;
        options.Password.RequireDigit = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 0;
        options.User.RequireUniqueEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = AccountLockout.MaxFailedAttempts;
        options.Lockout.DefaultLockoutTimeSpan = AccountLockout.FailedAttemptLockout;
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddAuthorization();

// Browser clients (Expo web, the admin app) live on other origins, so the API needs CORS.
// Auth is a bearer token in the Authorization header, never a cookie, so credentialed CORS is
// never needed — it is not enabled, which keeps a future cookie from silently becoming
// readable cross-site. Development allows any origin; elsewhere only Cors:AllowedOrigins (or
// any origin, without credentials, until that list is configured).
const string CorsPolicy = "ApiCors";
var corsAllowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsPolicy, policy =>
    {
        if (builder.Environment.IsDevelopment() || corsAllowedOrigins.Length == 0)
        {
            policy.AllowAnyOrigin();
        }
        else
        {
            policy.WithOrigins(corsAllowedOrigins);
        }

        policy.AllowAnyHeader().AllowAnyMethod();
    });
});

// Rate limiting: brute-force/spam protection on login and register. Partitioned per client
// IP — a plain AddFixedWindowLimiter is one bucket shared by every caller, which would cap
// the whole app at a handful of logins/registrations per minute across all users.
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 5);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// Feature registrations (each feature owns its own DI wiring)
// Notification must be registered before Auth: Auth's OTP sender depends on
// IEmailSender, which AddNotificationFeature registers.
builder.Services.AddNotificationFeature(builder.Configuration);
builder.Services.AddAuthFeature(builder.Configuration);
builder.Services.AddUsersFeature();
builder.Services.AddProfilesFeature();
builder.Services.AddDiscoverFeature();
builder.Services.AddMessagesFeature();
builder.Services.AddAdminFeature();
builder.Services.AddSafetyFeature();
builder.Services.AddAdvertisementsFeature();
builder.Services.AddSubscriptionsFeature(builder.Configuration);
builder.Services.AddScoped<IUserDataRemover, UserDataRemover>();
builder.Services.AddObjectStorage(builder.Configuration);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        // Enums serialize as their FE-matching camelCase string (e.g. "neverMarried"), not
        // numbers — see ProfileEnums.cs for the few members that need an explicit override.
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    });
builder.Services.AddOpenApi();

var app = builder.Build();

// The three core roles (SuperAdmin, Admin, User) must exist before anything below seeds
// users — DevSeedData assigns the User role, which throws if the role isn't there yet.
using (var roleScope = app.Services.CreateScope())
{
    var startupDb = roleScope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (useInMemoryDatabase)
    {
        startupDb.Database.EnsureCreated();
    }
    else
    {
        // Brings the Postgres schema up to date before anything queries it. The deploy only
        // publishes and restarts, so without this, new code ran against the old schema and
        // every query touching a new column failed with a 500. Migrations run in one
        // transaction each and are recorded in __EFMigrationsHistory, so this is a no-op when
        // nothing is pending. If one fails, startup fails loudly instead of serving 500s.
        var pending = (await startupDb.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            app.Logger.LogWarning("Applying {Count} pending database migration(s): {Migrations}",
                pending.Count, string.Join(", ", pending));
            await startupDb.Database.MigrateAsync();
            app.Logger.LogWarning("Database migrations applied.");
        }
    }

    var roleManager = roleScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var roleName in RoleNames.All)
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            await roleManager.CreateAsync(new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() });
        }
    }
}

if (useInMemoryDatabase)
{
    app.Logger.LogWarning(
        "No ConnectionStrings:DefaultConnection configured — using an in-memory database. " +
        "Data will not persist across restarts. Set a real Postgres connection string and run " +
        "'dotnet ef database update' to switch over.");

    using var scope = app.Services.CreateScope();
    await DevSeedData.SeedAsync(scope.ServiceProvider);
}
else if (builder.Configuration.GetValue<bool>("SeedDatabase"))
{
    // Opt-in, one-off seeding of a real (e.g. Postgres) database with the same dev sample
    // data used for the in-memory DB. Set "SeedDatabase": true only to run this once, then
    // turn it back off — it does not guard against re-seeding on every startup.
    using var scope = app.Services.CreateScope();
    await DevSeedData.SeedAsync(scope.ServiceProvider);
}

// Seeds one admin account from AdminSeed:Email/Password (appsettings.json, override via
// user-secrets) if it doesn't exist yet — idempotent, safe to run on every startup unlike the
// opt-in DevSeedData/SeedDatabase paths above. (Roles were ensured right after Build().)
using (var seedScope = app.Services.CreateScope())
{
    var roleManager = seedScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

    // Backfills the "User" role onto any account created before role assignment existed —
    // a no-op once every user has at least one role.
    var seedDbContext = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
    var userRoleId = (await roleManager.FindByNameAsync(RoleNames.User))!.Id;
    var userIdsWithoutRoles = await seedDbContext.Users
        .Where(u => !seedDbContext.UserRoles.Any(ur => ur.UserId == u.Id))
        .Select(u => u.Id)
        .ToListAsync();
    if (userIdsWithoutRoles.Count > 0)
    {
        seedDbContext.UserRoles.AddRange(
            userIdsWithoutRoles.Select(userId => new IdentityUserRole<Guid> { UserId = userId, RoleId = userRoleId }));
        await seedDbContext.SaveChangesAsync();
    }

    var adminEmail = builder.Configuration["AdminSeed:Email"];
    var adminPassword = builder.Configuration["AdminSeed:Password"];
    if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
    {
        var userManager = seedScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var adminUser = await userManager.FindByEmailAsync(adminEmail);
        if (adminUser is null)
        {
            adminUser = ApplicationUser.Create(adminEmail, "Admin", "User");
            adminUser.EmailConfirmed = true;
            var created = await userManager.CreateAsync(adminUser, adminPassword);
            if (!created.Succeeded)
            {
                app.Logger.LogError("Could not seed the admin account: {Errors}",
                    string.Join(" ", created.Errors.Select(e => e.Description)));
                adminUser = null;
            }
        }

        // The seeded account is the root of the role hierarchy: only a SuperAdmin can create
        // or change other admin accounts (see AdminUserService), so it needs both roles.
        foreach (var role in adminUser is null ? [] : new[] { RoleNames.Admin, RoleNames.SuperAdmin })
        {
            if (!await userManager.IsInRoleAsync(adminUser!, role))
            {
                await userManager.AddToRoleAsync(adminUser!, role);
            }
        }
    }

    // Opt-in: 5 rows of test data per table (see TestSeedData). Runs after the roles exist.
    if (builder.Configuration.GetValue<bool>("SeedTestData"))
    {
        await TestSeedData.SeedAsync(seedScope.ServiceProvider, app.Logger);
    }
}

// Production runs behind a reverse proxy on 127.0.0.1, so without this every request's
// RemoteIpAddress is the proxy's and the per-IP auth rate limit collapses into one shared
// bucket. Only loopback proxies are trusted by default, so clients can't spoof the header.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

app.UseMiddleware<ExceptionHandlingMiddleware>();

// The OpenAPI document maps every endpoint and DTO — useful while developing, needless
// reconnaissance for anyone else.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseCors(CorsPolicy);

app.UseRateLimiter();

app.UseAuthentication();
app.UseMiddleware<LastActiveTrackingMiddleware>();
app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program
{
}
