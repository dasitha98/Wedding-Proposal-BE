using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

/// The super-admin database pages (/api/admin/database): every table, with CRUD.
public class AdminDatabaseTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Base = "/api/admin/database/tables";
    private readonly HttpClient _client = factory.CreateClient();

    private Task<TestUser> SuperAdminAsync() => _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

    private async Task<ApiResult> CreateAsync(TestUser admin, string table, object values) =>
        await _client.ApiPost($"{Base}/{table}/rows", admin, Body(values));

    private async Task<ApiResult> UpdateAsync(TestUser admin, string table, string key, object values) =>
        await _client.ApiPut($"{Base}/{table}/rows/{key}", admin, Body(values));

    /// Column names are sent as written; the client's default JSON options would camel-case them.
    private static JsonObject Body(object values) => new() { ["values"] = JsonSerializer.SerializeToNode(values) };

    private async Task<JsonArray> SearchAsync(TestUser admin, string table, object search) =>
        (await _client.ApiGet($"{Base}/{table}/rows?pageSize=100&search={Uri.EscapeDataString(search.ToString()!)}", admin))
        .AssertOk().Data!["items"]!.AsArray();

    private static string Key(ApiResult row) => row.AssertOk().Data!["key"]!.GetValue<string>();

    [Fact]
    public async Task Only_super_admins_get_in()
    {
        var super = await SuperAdminAsync();
        var member = await _client.RegisterAsync(factory, "Plain");
        var email = $"admin-{Guid.NewGuid():N}@example.test";
        (await _client.ApiPost("/api/admin/users", super, new { firstName = "Only", lastName = "Admin", email, password = "AdminPass123", roles = new[] { "Admin" } })).AssertOk();
        var admin = await _client.LoginAsync(email, "AdminPass123");

        (await _client.ApiGet("/api/admin/users", admin)).AssertOk(); // a real admin everywhere else
        foreach (var refused in new[] { admin, member })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiGet(Base, refused)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiGet($"{Base}/Users/rows", refused)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(refused, "Roles", new { Name = "X" })).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiDelete($"{Base}/Users/rows/{super.UserId}", refused)).Status);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet(Base)).Status);
        (await _client.ApiGet(Base, super)).AssertOk();
    }

    [Fact]
    public async Task Secrets_are_masked_and_never_searchable()
    {
        var admin = await SuperAdminAsync();
        var tables = (await _client.ApiGet(Base, admin)).AssertOk().Data!.AsArray();

        var secrets = tables.SelectMany(t => t!["columns"]!.AsArray()
            .Where(c => c!["isSecret"]!.GetValue<bool>())
            .Select(c => $"{t["name"]}.{c!["name"]}")).ToHashSet();
        Assert.Superset(new HashSet<string>
        {
            "Users.PasswordHash", "Users.SecurityStamp", "RefreshTokens.Token", "RefreshTokens.ReplacedByToken",
            "PasswordResetOtps.CodeHash", "EmailVerificationOtps.CodeHash"
        }, secrets);

        foreach (var name in secrets)
        {
            var (table, column) = (name.Split('.')[0], name.Split('.')[1]);
            var rows = (await _client.ApiGet($"{Base}/{table}/rows?sort={column}", admin)).AssertOk().Data!["items"]!.AsArray();
            Assert.All(rows, r => Assert.True(r!["values"]![column] is null || r["values"]![column]!.GetValue<string>() == "••••••••", name));
        }

        // Every Identity v3 password hash starts with "AQAAAA"; a match would leak hashes piece by piece.
        Assert.Empty(await SearchAsync(admin, "Users", "AQAAAA"));
    }

    [Fact]
    public async Task Users_can_be_created_edited_and_deleted()
    {
        var admin = await SuperAdminAsync();
        var email = $"db-{Guid.NewGuid():N}@example.test";
        (await CreateAsync(admin, "Users", new { FirstName = "Db", Email = "nonsense", PasswordHash = "FirstPass123" })).AssertError("VALIDATION_ERROR");
        (await CreateAsync(admin, "Users", new { FirstName = "Db", Email = email })).AssertError("VALIDATION_ERROR");
        var key = Key(await CreateAsync(admin, "Users", new { FirstName = "Db", LastName = "User", Email = email, PasswordHash = "FirstPass123", PhoneNumber = "+94771234567" }));

        // The password was hashed, not stored as typed: it signs in.
        var user = await _client.LoginAsync(email, "FirstPass123");
        (await CreateAsync(admin, "Users", new { FirstName = "Db", Email = email, PasswordHash = "FirstPass123" })).AssertError("EMAIL_IN_USE");

        // A new password ends the old sessions; a new email is the new sign-in name.
        (await UpdateAsync(admin, "Users", key, new { PasswordHash = "short" })).AssertError("VALIDATION_ERROR");
        (await UpdateAsync(admin, "Users", key, new { PasswordHash = "SecondPass123", Email = $"new-{email}" })).AssertOk();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/profiles/me", user)).Status);
        Assert.False((await _client.ApiPost("/api/auth/refresh", body: new { refreshToken = user.RefreshToken })).Success);
        user = await _client.LoginAsync($"new-{email}", "SecondPass123");

        // Suspending through LockoutEnd works like the Users page: access stops at once.
        (await UpdateAsync(admin, "Users", key, new { LockoutEnd = "9999-12-31T00:00:00Z" })).AssertOk();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/profiles/me", user)).Status);
        Assert.False((await _client.ApiPost("/api/auth/login", body: new { email = $"new-{email}", password = "SecondPass123" })).Success);
        (await UpdateAsync(admin, "Users", key, new { LockoutEnd = (string?)null })).AssertOk();
        await _client.LoginAsync($"new-{email}", "SecondPass123");

        (await _client.ApiDelete($"{Base}/Users/rows/{key}", admin)).AssertOk();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.ApiGet($"{Base}/Users/rows/{key}", admin)).Status);
        Assert.Empty(await SearchAsync(admin, "RefreshTokens", key)); // nothing of theirs left behind

        var log = (await _client.ApiGet("/api/admin/audit-logs?search=AdminDatabase.Create&pageSize=100", admin)).AssertOk().Data!["items"]!.ToJsonString();
        Assert.DoesNotContain("FirstPass123", log);
    }

    [Fact]
    public async Task Super_admins_cannot_lock_themselves_out()
    {
        var admin = await SuperAdminAsync();
        var ownRole = (await SearchAsync(admin, "UserRoles", admin.UserId)).First()!["key"]!.GetValue<string>();

        (await _client.ApiDelete($"{Base}/Users/rows/{admin.UserId}", admin)).AssertError("FORBIDDEN");
        (await UpdateAsync(admin, "Users", admin.UserId.ToString(), new { LockoutEnd = "9999-12-31T00:00:00Z" })).AssertError("FORBIDDEN");
        (await _client.ApiDelete($"{Base}/UserRoles/rows/{ownRole}", admin)).AssertError("FORBIDDEN");
        foreach (var role in await SearchAsync(admin, "Roles", "Admin"))
        {
            (await _client.ApiDelete($"{Base}/Roles/rows/{role!["key"]}", admin)).AssertError("FORBIDDEN");
            (await UpdateAsync(admin, "Roles", role["key"]!.GetValue<string>(), new { Name = "Renamed" })).AssertError("FORBIDDEN");
        }

        (await _client.ApiGet(Base, admin)).AssertOk();
    }

    [Fact]
    public async Task Roles_can_be_managed_and_take_effect()
    {
        var admin = await SuperAdminAsync();
        var member = await _client.RegisterAsync(factory, "Promoted");
        var adminRole = (await SearchAsync(admin, "Roles", "Admin")).First(r => r!["label"]!.GetValue<string>() == "Admin")!["key"]!.GetValue<string>();

        var key = Key(await CreateAsync(admin, "UserRoles", new { member.UserId, RoleId = adminRole }));
        (await CreateAsync(admin, "UserRoles", new { member.UserId, RoleId = adminRole })).AssertError("DUPLICATE");
        var promoted = await _client.LoginAsync(member.Email, member.Password);
        (await _client.ApiGet("/api/admin/users", promoted)).AssertOk();

        var custom = Key(await CreateAsync(admin, "Roles", new { Name = "Support" }));
        (await UpdateAsync(admin, "Roles", custom, new { Name = "Helpdesk" })).AssertOk();
        var moved = Key(await UpdateAsync(admin, "UserRoles", key, new { RoleId = custom }));
        Assert.Equal($"{member.UserId}_{custom}", moved);
        // The admin role is gone, and so is the access token that carried it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet("/api/admin/users", promoted)).Status);

        (await _client.ApiDelete($"{Base}/Roles/rows/{custom}", admin)).AssertOk();
        Assert.Single(await SearchAsync(admin, "UserRoles", member.UserId)); // just "User" left
    }

    [Fact]
    public async Task The_audit_log_is_visible_but_read_only()
    {
        var admin = await SuperAdminAsync();
        var key = Key(await CreateAsync(admin, "Roles", new { Name = $"Audited{Guid.NewGuid():N}" }));

        var entry = Assert.Single(await SearchAsync(admin, "AdminAuditLogs", key))!;
        Assert.Equal("AdminDatabase.Create", entry["values"]!["Action"]!.GetValue<string>());
        Assert.Equal("Roles", entry["values"]!["TargetLabel"]!.GetValue<string>());

        var entryKey = entry["key"]!.GetValue<string>();
        (await UpdateAsync(admin, "AdminAuditLogs", entryKey, new { ActorEmail = "someone@else.test" })).AssertError("FORBIDDEN");
        (await _client.ApiDelete($"{Base}/AdminAuditLogs/rows/{entryKey}", admin)).AssertError("FORBIDDEN");
        (await CreateAsync(admin, "AdminAuditLogs", new { Action = "Forged" })).AssertError("FORBIDDEN");
    }

    [Fact]
    public async Task Bad_values_are_rejected_with_a_reason()
    {
        var admin = await SuperAdminAsync();
        var member = await _client.RegisterAsync(factory, "Careful");
        var profile = member.ProfileId.ToString();

        Assert.Contains("no column", (await UpdateAsync(admin, "Profiles", profile, new { Nope = 1 })).AssertError("VALIDATION_ERROR").Error);
        foreach (var values in new object[]
                 {
                     new { FirstName = "" },
                     new { FirstName = new string('x', 51) },
                     new { BasicInfo_Gender = "Robot" },
                     new { BasicInfo_Gender = "7" },
                     new { DateOfBirth = DateTime.UtcNow.AddYears(-10).ToString("yyyy-MM-dd") },
                     new { UserId = Guid.NewGuid() },
                     new { IsGold = "yes" },
                     new { ContactPhoneNumber = "call me" },
                 })
        {
            var rejected = (await UpdateAsync(admin, "Profiles", profile, values)).AssertError("VALIDATION_ERROR");
            Assert.DoesNotContain("no column", rejected.Error);
        }

        (await CreateAsync(admin, "ProfilePhoto", new { member.ProfileId, Uri = "javascript:alert(1)" })).AssertError("VALIDATION_ERROR");
        (await CreateAsync(admin, "UserBlocks", new { BlockerUserId = member.UserId, BlockedUserId = member.UserId })).AssertError("VALIDATION_ERROR");
        (await UpdateAsync(admin, "Users", member.UserId.ToString(), new { SecurityStamp = "known" })).AssertError("VALIDATION_ERROR");
        Assert.Equal(HttpStatusCode.NotFound, (await _client.ApiGet($"{Base}/__EFMigrationsHistory/rows", admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.ApiGet($"{Base}/Users/rows/not-an-id", admin)).Status);

        var saved = (await _client.ApiGet($"{Base}/Profiles/rows/{profile}", admin)).AssertOk().Data!["values"]!;
        Assert.Equal("Careful", saved["FirstName"]!.GetValue<string>());
    }

    [Fact]
    public async Task Editing_a_subscription_keeps_gold_in_step()
    {
        var admin = await SuperAdminAsync();
        var member = await _client.RegisterAsync(factory, "Golden");
        async Task<bool> IsGold() => (await _client.ApiGet($"{Base}/Profiles/rows/{member.ProfileId}", admin)).AssertOk().Data!["values"]!["IsGold"]!.GetValue<bool>();

        var now = DateTime.UtcNow;
        var values = new { member.UserId, PlanCode = "admin-grant", Months = 1, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(30), Status = "Active", Source = "AdminGrant" };
        var key = Key(await CreateAsync(admin, "Subscriptions", values));
        Assert.True(await IsGold());
        (await UpdateAsync(admin, "Subscriptions", key, new { EndsAt = now.AddDays(-2) })).AssertError("VALIDATION_ERROR");
        (await UpdateAsync(admin, "Subscriptions", key, new { Status = "Cancelled" })).AssertOk();
        Assert.False(await IsGold());
        (await UpdateAsync(admin, "Subscriptions", key, new { Status = "Active" })).AssertOk();
        Assert.True(await IsGold());
        (await _client.ApiDelete($"{Base}/Subscriptions/rows/{key}", admin)).AssertOk();
        Assert.False(await IsGold());
    }
}

/// The same pages on real Postgres: the generated SQL, the real schema and its constraints.
public class AdminDatabasePostgresTests(PostgresApiFactory factory) : IClassFixture<PostgresApiFactory>
{
    private const string Base = "/api/admin/database/tables";

    [PostgresFact]
    public async Task Every_table_matches_the_database_and_supports_crud()
    {
        var client = factory.CreateClient();
        var admin = await client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);
        var tables = (await client.ApiGet(Base, admin)).AssertOk().Data!.AsArray();

        // Same tables and columns as the database, in the same order.
        var shown = string.Join("\n", tables.OrderBy(t => t!["name"]!.GetValue<string>(), StringComparer.Ordinal)
            .SelectMany(t => t!["columns"]!.AsArray().Select(c => $"{t["name"]}.{c!["name"]}")));
        var actual = await factory.ScalarAsync<string>(
            """
            SELECT string_agg(c.table_name || '.' || c.column_name, E'\n' ORDER BY c.table_name COLLATE "C", c.ordinal_position)
            FROM information_schema.columns c WHERE c.table_schema = 'public' AND c.table_name <> '__EFMigrationsHistory'
            """);
        Assert.Equal(actual, shown);

        // Create one of everything, filling in exactly what the page marks as required.
        async Task<string> User(string name) => Key(await Create("Users", new JsonObject
        {
            ["FirstName"] = name, ["Email"] = $"{name}@example.test", ["PasswordHash"] = "Password123"
        }));
        async Task<ApiResult> Create(string table, JsonObject values) => await client.ApiPost($"{Base}/{table}/rows", admin, new JsonObject { ["values"] = values });
        static string Key(ApiResult row) => row.AssertOk().Data!["key"]!.GetValue<string>();

        var ids = new Dictionary<string, string>();
        var (userA, userB) = (await User("anna"), await User("ben"));
        ids["Users"] = userA;
        foreach (var name in new[]
                 {
                     "Roles", "UserRoles", "Profiles", "ProfilePhoto", "Sibling", "ProfileFavourites", "ProfileConnectionRequests",
                     "Conversations", "Messages", "UserBlocks", "Payments", "Subscriptions", "Reports", "UserNotifications",
                     "RefreshTokens", "PasswordResetOtps", "EmailVerificationOtps", "Advertisements"
                 })
        {
            var table = tables.First(t => t!["name"]!.GetValue<string>() == name)!;
            var values = new JsonObject();
            foreach (var c in table["columns"]!.AsArray().Where(c => c!["isRequired"]!.GetValue<bool>()))
            {
                var column = c!["name"]!.GetValue<string>();
                values[column] = c["kind"]!.GetValue<string>() switch
                {
                    "guid" => c["references"]?.GetValue<string>() is { } target
                        ? column is "TargetUserId" or "BlockedUserId" or "UserBId" or "ReportedUserId" ? userB : ids[target]
                        : Guid.NewGuid().ToString(),
                    "enum" => c["options"]![0]!.GetValue<string>(),
                    "integer" => 1,
                    "decimal" => 10.50m,
                    "date" => "1995-05-05",
                    "datetime" => column == "StartsAt" ? "2026-01-01T00:00:00Z" : "2030-01-01T00:00:00Z",
                    _ when column == "Uri" => "https://cdn.example.test/a.jpg",
                    _ when column == "Currency" => "LKR",
                    _ when column == "Email" => "code@example.test",
                    _ => "Text"
                };
            }

            var created = await Create(name, values);
            Assert.True(created.Success, $"{name}: {created.Error}");
            ids[name] = Key(created);
        }

        // Every column sorts, every table searches, every row opens and saves unchanged.
        foreach (var table in tables)
        {
            var name = table!["name"]!.GetValue<string>();
            foreach (var column in table["columns"]!.AsArray())
            {
                (await client.ApiGet($"{Base}/{name}/rows?sort={column!["name"]}&desc=true", admin)).AssertOk();
            }

            foreach (var term in new[] { "text", "pending", userA, "%27;--", "%00" })
            {
                (await client.ApiGet($"{Base}/{name}/rows?search={term}", admin)).AssertOk();
            }

            if (table["isReadOnly"]!.GetValue<bool>()) continue;
            var row = (await client.ApiGet($"{Base}/{name}/rows/{ids[name]}", admin)).AssertOk().Data!["values"]!.AsObject();
            var editable = new JsonObject(table["columns"]!.AsArray()
                .Where(c => c!["canUpdate"]!.GetValue<bool>() && c["kind"]!.GetValue<string>() != "password")
                .Select(c => c!["name"]!.GetValue<string>())
                .Select(c => KeyValuePair.Create(c, row[c]?.DeepClone())));
            (await client.ApiPut($"{Base}/{name}/rows/{ids[name]}", admin, new JsonObject { ["values"] = editable })).AssertOk();
        }

        // Real edits, including a value object, an array, a nullable enum and clearing a column.
        var profile = $"{Base}/Profiles/rows/{ids["Profiles"]}";
        var edited = (await client.ApiPut(profile, admin, new JsonObject
        {
            ["values"] = new JsonObject { ["BasicInfo_Race"] = "Sinhala", ["Hobbies"] = new JsonArray("Chess", "Tea"), ["ManagedBy"] = null, ["AboutMe"] = "Hi" }
        })).AssertOk().Data!["values"]!;
        Assert.Equal("Sinhala", edited["BasicInfo_Race"]!.GetValue<string>());
        Assert.Equal(2, edited["Hobbies"]!.AsArray().Count);
        Assert.Equal("Sinhala", await factory.ScalarAsync<string>("""SELECT "BasicInfo_Race" FROM "Profiles" WHERE "Id" = @id""", ("id", Guid.Parse(ids["Profiles"]))));

        // Database constraints come back as readable errors.
        var duplicate = (await Create("ProfileFavourites", new JsonObject { ["UserId"] = userA, ["TargetProfileId"] = ids["Profiles"] })).AssertError("DUPLICATE");
        Assert.Contains("UserId and TargetProfileId", duplicate.Error);
        var bad = await Create("Users", new JsonObject { ["FirstName"] = "half", ["Email"] = "half@example.test", ["PasswordHash"] = "Password123", ["ProfileImageUrl"] = "nope" });
        bad.AssertError("VALIDATION_ERROR");
        Assert.Equal(0L, await factory.ScalarAsync<long>("""SELECT count(*) FROM "Users" WHERE "Email" = 'half@example.test'""")); // rolled back

        // Deleting a conversation takes its messages with it; then everything else goes too.
        (await client.ApiDelete($"{Base}/Conversations/rows/{ids["Conversations"]}", admin)).AssertOk();
        Assert.Equal(HttpStatusCode.NotFound, (await client.ApiGet($"{Base}/Messages/rows/{ids["Messages"]}", admin)).Status);
        foreach (var name in ids.Keys.Except(["Conversations", "Messages", "Users"]).OrderBy(n => n is "Roles" or "Profiles"))
        {
            (await client.ApiDelete($"{Base}/{name}/rows/{ids[name]}", admin)).AssertOk();
        }

        (await client.ApiDelete($"{Base}/Users/rows/{userA}", admin)).AssertOk();
    }
}
