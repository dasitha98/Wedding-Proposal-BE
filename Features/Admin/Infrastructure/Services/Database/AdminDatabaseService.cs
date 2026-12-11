using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Messages.Domain.Entities;
using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Features.Profiles.Domain.Entities;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services.Database;

/// Create, read, update and delete on any table, driven by DbSchema. Rows are written as they
/// are, except where that would break the app: accounts and roles go through Identity, and
/// CheckRowAsync holds the rules the domain entities otherwise enforce in their own methods.
public class AdminDatabaseService : IAdminDatabaseService
{
    private readonly AppDbContext _dbContext;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<IdentityRole<Guid>> _roleManager;
    private readonly IAdminUserService _users;
    private readonly IAuthResponseFactory _sessions;
    private readonly IMembershipService _membership;
    private readonly ILogger<AdminDatabaseService> _logger;
    private readonly IReadOnlyList<DbTable> _tables;

    public AdminDatabaseService(
        AppDbContext dbContext, UserManager<ApplicationUser> userManager, RoleManager<IdentityRole<Guid>> roleManager,
        IAdminUserService users, IAuthResponseFactory sessions, IMembershipService membership, ILogger<AdminDatabaseService> logger)
    {
        _dbContext = dbContext;
        _userManager = userManager;
        _roleManager = roleManager;
        _users = users;
        _sessions = sessions;
        _membership = membership;
        _logger = logger;
        _tables = DbSchema.Read(dbContext.Model);
    }

    public async Task<IReadOnlyList<AdminDbTableDto>> ListTablesAsync()
    {
        var positions = await ColumnPositionsAsync();
        var tables = new List<AdminDbTableDto>();
        foreach (var table in _tables)
        {
            var columns = table.Columns
                .OrderBy(c => positions.GetValueOrDefault($"{table.Name}.{c.Name}", int.MaxValue))
                .Select(c => new AdminDbColumnDto(
                    c.Name, _dbContext.Database.IsRelational() ? c.Property.GetColumnType() : c.Type.Name, c.Kind,
                    c.IsKey, c.Property.IsNullable, c.IsRequired, c.IsSecret,
                    c.CanCreate && !table.IsReadOnly, c.CanUpdate && !table.IsReadOnly,
                    c.Kind == "password" ? null : c.Property.GetMaxLength(),
                    c.Type.IsEnum ? Enum.GetNames(c.Type) : null, c.References))
                .ToList();
            tables.Add(new AdminDbTableDto(
                table.Name, await IDbTableReader.For(_dbContext, table).CountAsync(), table.IsReadOnly, table.Note, columns));
        }

        return tables;
    }

    public async Task<Result<AdminPagedResponse<AdminDbRowDto>>> ListRowsAsync(string tableName, AdminDbRowListRequest request)
    {
        if (FindTable(tableName) is not { } table) return UnknownTable<AdminPagedResponse<AdminDbRowDto>>();

        var rows = await IDbTableReader.For(_dbContext, table)
            .PageAsync(request.Search, request.Sort, request.Desc, request.Page, request.PageSize);
        return Result.Success(new AdminPagedResponse<AdminDbRowDto>(
            rows.Items.Select(r => ToDto(table, r)).ToList(), rows.TotalCount, rows.TotalPages, rows.Page, rows.PageSize));
    }

    public async Task<Result<AdminDbRowDto>> GetRowAsync(string tableName, string key)
    {
        if (FindTable(tableName) is not { } table) return UnknownTable<AdminDbRowDto>();
        return await FindRowAsync(table, key) is { } row ? Result.Success(ToDto(table, row)) : UnknownRow<AdminDbRowDto>();
    }

    public async Task<Result<AdminDbRowDto>> CreateRowAsync(Guid actorId, string tableName, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (FindTable(tableName) is not { } table) return UnknownTable<AdminDbRowDto>();
        if (table.IsReadOnly) return ReadOnly<AdminDbRowDto>(table);
        if (Parse(table, values, isCreate: true, out var changes) is { } invalid) return Invalid<AdminDbRowDto>(invalid);

        return await SaveAsync(async () =>
        {
            if (await CheckReferencesAsync(changes) is { } missing) return Invalid<AdminDbRowDto>(missing);

            return table.Entity.ClrType switch
            {
                var t when t == typeof(ApplicationUser) => await CreateUserAsync(actorId, table, changes),
                var t when t == typeof(IdentityRole<Guid>) => await CreateRoleAsync(table, changes),
                var t when t == typeof(IdentityUserRole<Guid>) => await SetUserRoleAsync(actorId, table, current: null, changes),
                _ => await CreateEntityAsync(table, changes)
            };
        });
    }

    public async Task<Result<AdminDbRowDto>> UpdateRowAsync(
        Guid actorId, string tableName, string key, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (FindTable(tableName) is not { } table) return UnknownTable<AdminDbRowDto>();
        if (table.IsReadOnly) return ReadOnly<AdminDbRowDto>(table);
        if (Parse(table, values, isCreate: false, out var changes) is { } invalid) return Invalid<AdminDbRowDto>(invalid);

        return await SaveAsync(async () =>
        {
            if (await FindRowAsync(table, key) is not { } row) return UnknownRow<AdminDbRowDto>();

            // Only real changes count: an untouched id may point at an account that has since
            // been deleted (reports and payments are kept), and that must stay editable.
            foreach (var column in changes.Keys.Where(c => c.Kind != "password" && Equals(c.Read(row), changes[c])).ToList())
            {
                changes.Remove(column);
            }

            if (changes.Count == 0) return Result.Success(ToDto(table, row));
            if (await CheckReferencesAsync(changes) is { } missing) return Invalid<AdminDbRowDto>(missing);

            return row switch
            {
                ApplicationUser user => await UpdateUserAsync(actorId, table, user, changes),
                IdentityRole<Guid> role => await UpdateRoleAsync(table, role, changes),
                IdentityUserRole<Guid> userRole => await SetUserRoleAsync(actorId, table, userRole, changes),
                _ => await WriteEntityAsync(table, row, changes, isNew: false)
            };
        });
    }

    public async Task<Result> DeleteRowAsync(Guid actorId, string tableName, string key)
    {
        if (FindTable(tableName) is not { } table) return UnknownTable<bool>();
        if (table.IsReadOnly) return ReadOnly<bool>(table);

        return await SaveAsync(async () =>
        {
            if (await FindRowAsync(table, key) is not { } row) return UnknownRow<bool>();

            switch (row)
            {
                case ApplicationUser user:
                    // Removes everything the account owns, and refuses deleting yourself.
                    var deleted = await _users.DeleteAsync(actorId, user.Id);
                    return deleted.IsSuccess ? Result.Success(true) : Result.Failure<bool>(deleted.Error!, deleted.ErrorCode);
                case IdentityRole<Guid> role when IsBuiltIn(role):
                    return Forbidden<bool>("Built-in roles can't be deleted.");
                case IdentityUserRole<Guid> userRole when userRole.UserId == actorId:
                    return Forbidden<bool>("You can't change your own roles.");
            }

            await StageDependentsAsync(table, row);
            _dbContext.Remove(row);
            await _dbContext.SaveChangesAsync();

            if (row is Subscription subscription) await _membership.SyncMembersAsync([subscription.UserId]);
            if (row is IdentityUserRole<Guid> removed) await RefreshAccessAsync(removed.UserId);
            return Result.Success(true);
        });
    }

    // ---- Ordinary tables ----

    private async Task<Result<AdminDbRowDto>> CreateEntityAsync(DbTable table, Dictionary<DbColumn, object?> changes)
    {
        var type = table.Entity.ClrType;
        // Profile's value objects and defaults come from its factory; the rest are flat rows.
        var row = type == typeof(Profile)
            ? Profile.CreateBlank(Guid.Empty, string.Empty, string.Empty, default)
            : Activator.CreateInstance(type, nonPublic: true)!;

        var now = DateTime.UtcNow;
        foreach (var column in table.Columns)
        {
            if (column.IsKey) column.Write(row, Guid.NewGuid());
            else if (column.Name is "CreatedAt" or "UpdatedAt" or "SentAt" or "SessionStartedAt") column.Write(row, now);
            // A token or code nobody knows: the row is valid but can't be used to sign in.
            else if (column.IsSecret && !column.Property.IsNullable) column.Write(row, RandomNumberGenerator.GetHexString(64));
        }

        return await WriteEntityAsync(table, row, changes, isNew: true);
    }

    private async Task<Result<AdminDbRowDto>> WriteEntityAsync(DbTable table, object row, Dictionary<DbColumn, object?> changes, bool isNew)
    {
        var affectedMembers = new List<Guid>();
        if (row is Subscription before && !isNew) affectedMembers.Add(before.UserId);

        Apply(table, row, changes);
        foreach (var version in table.Columns.Where(c => c.Property.IsConcurrencyToken && c.Type == typeof(Guid)))
        {
            version.Write(row, Guid.NewGuid());
        }

        if (await CheckRowAsync(table, row, changes) is { } invalid) return Invalid<AdminDbRowDto>(invalid);

        if (isNew) _dbContext.Add(row);
        await _dbContext.SaveChangesAsync();

        if (row is Subscription after) await _membership.SyncMembersAsync([.. affectedMembers, after.UserId]);
        return Result.Success(ToDto(table, row));
    }

    private static void Apply(DbTable table, object row, Dictionary<DbColumn, object?> changes)
    {
        foreach (var (column, value) in changes) column.Write(row, value);
        if (table.Find("UpdatedAt") is { } updatedAt && !changes.ContainsKey(updatedAt)) updatedAt.Write(row, DateTime.UtcNow);
    }

    /// Rules the entities enforce in their own methods, which a raw write goes around.
    private async Task<string?> CheckRowAsync(DbTable table, object row, Dictionary<DbColumn, object?> changes)
    {
        bool Changed(string column) => changes.Keys.Any(c => c.Name == column);

        switch (row)
        {
            case Profile p:
                return ProfileValidator.Validate(
                    Changed("FirstName") ? p.FirstName : null,
                    Changed("LastName") ? p.LastName : null,
                    Changed("DateOfBirth") ? p.DateOfBirth : null,
                    siblingCount: Changed("Family_SiblingCount") ? p.Family.SiblingCount : null,
                    contactPhoneNumber: Changed("ContactPhoneNumber") ? p.ContactPhoneNumber : null);
            case ProfilePhoto photo when Changed("Uri"):
                return ProfileValidator.Validate(photoUris: [photo.Uri]);
            case ProfileConnectionRequest r when r.RequesterUserId == r.TargetUserId:
            case UserBlock b when b.BlockerUserId == b.BlockedUserId:
            case Conversation same when same.UserAId == same.UserBId:
                return "The two users must be different.";
            case Conversation c when c.UserAId.CompareTo(c.UserBId) > 0:
                // The app always looks a conversation up with the smaller id first (Conversation.Create).
                Swap(table, c, "UserAId", "UserBId");
                Swap(table, c, "LastReadAtA", "LastReadAtB");
                return null;
            case Message m when Changed("SenderUserId") || Changed("ConversationId"):
                return await _dbContext.Conversations.AnyAsync(c =>
                    c.Id == m.ConversationId && (c.UserAId == m.SenderUserId || c.UserBId == m.SenderUserId))
                    ? null
                    : "The sender must be one of the two users in the conversation.";
            case Subscription s:
                return s.EndsAt <= s.StartsAt ? "EndsAt must be after StartsAt."
                    : s.Months < 1 ? "Months must be at least 1."
                    : null;
            case Payment p:
                return p.Amount < 0 ? "Amount can't be negative."
                    : p.Months < 1 ? "Months must be at least 1."
                    : null;
            default:
                return null;
        }
    }

    private static void Swap(DbTable table, object row, string first, string second)
    {
        var (a, b) = (table.Find(first)!, table.Find(second)!);
        var (valueA, valueB) = (a.Read(row), b.Read(row));
        a.Write(row, valueB);
        b.Write(row, valueA);
    }

    /// Postgres removes dependent rows (a conversation's messages…) by foreign key. The
    /// in-memory dev database doesn't, so there they are removed here.
    private async Task StageDependentsAsync(DbTable table, object row)
    {
        if (_dbContext.Database.IsRelational()) return;

        var id = table.Columns.First(c => c.IsKey).Read(row);
        foreach (var foreignKey in table.Entity.GetReferencingForeignKeys().Where(f => !f.IsOwnership && f.DeleteBehavior == DeleteBehavior.Cascade))
        {
            var dependents = _tables.First(t => t.Entity == foreignKey.DeclaringEntityType);
            var link = dependents.Columns.First(c => c.Property == foreignKey.Properties[0]);
            var rows = await IDbTableReader.For(_dbContext, dependents).AllAsync();
            _dbContext.RemoveRange(rows.Where(d => Equals(link.Read(d), id)));
        }
    }

    // ---- Accounts and roles ----

    private async Task<Result<AdminDbRowDto>> CreateUserAsync(Guid actorId, DbTable table, Dictionary<DbColumn, object?> changes)
    {
        string? Take(string name)
        {
            changes.Remove(table.Find(name)!, out var value);
            return value as string;
        }

        var email = Take("Email")!;
        if (!IsEmail(email)) return Invalid<AdminDbRowDto>("Email is not a valid email address.");

        var created = await _users.CreateAsync(actorId, new AdminCreateUserRequest
        {
            Email = email,
            FirstName = Take("FirstName")!,
            LastName = Take("LastName") ?? string.Empty,
            Password = Take("PasswordHash")!
        });
        if (created.IsFailure) return Result.Failure<AdminDbRowDto>(created.Error!, created.ErrorCode);

        var user = (await _userManager.FindByIdAsync(created.Value.Id.ToString()))!;
        return changes.Count == 0 ? Result.Success(ToDto(table, user)) : await UpdateUserAsync(actorId, table, user, changes);
    }

    private async Task<Result<AdminDbRowDto>> UpdateUserAsync(Guid actorId, DbTable table, ApplicationUser user, Dictionary<DbColumn, object?> changes)
    {
        bool Take(string name, out object? value) => changes.Remove(table.Find(name)!, out value);

        if (user.Id == actorId && changes.Keys.Any(c => c.Name is "LockoutEnd" or "EmailConfirmed"))
        {
            return Forbidden<AdminDbRowDto>("You can't suspend or unverify your own account.");
        }

        if (changes.GetValueOrDefault(table.Find("ProfileImageUrl")!) is string image
            && ProfileValidator.Validate(photoUris: [image]) is { } badImage)
        {
            return Invalid<AdminDbRowDto>(badImage);
        }

        if (Take("Email", out var email))
        {
            if (!IsEmail((string)email!)) return Invalid<AdminDbRowDto>("Email is not a valid email address.");
            // Checks it is free, keeps UserName in step and leaves EmailConfirmed as it was.
            var renamed = await _users.UpdateAsync(actorId, user.Id, new AdminUpdateUserRequest { Email = (string)email! });
            if (renamed.IsFailure) return Result.Failure<AdminDbRowDto>(renamed.Error!, renamed.ErrorCode);
        }

        if (Take("PasswordHash", out var password))
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            if (Failed(await _userManager.ResetPasswordAsync(user, token, (string)password!)) is { } weak) return weak;
            await _sessions.RevokeAllSessionsAsync(user.Id);
        }

        var wasSuspended = AccountLockout.IsSuspended(user);
        Apply(table, user, changes);
        // Identity ignores LockoutEnd unless lockout is enabled for the account.
        if (changes.ContainsKey(table.Find("LockoutEnd")!) && user.LockoutEnd is not null) user.LockoutEnabled = true;
        if (Failed(await _userManager.UpdateAsync(user)) is { } rejected) return rejected;

        if (!wasSuspended && AccountLockout.IsSuspended(user))
        {
            await _sessions.RevokeAllSessionsAsync(user.Id);
            await _userManager.UpdateSecurityStampAsync(user);
        }

        return Result.Success(ToDto(table, user));
    }

    private async Task<Result<AdminDbRowDto>> CreateRoleAsync(DbTable table, Dictionary<DbColumn, object?> changes)
    {
        if (changes.GetValueOrDefault(table.Find("Name")!) is not string name) return Invalid<AdminDbRowDto>("Name is required.");
        var role = new IdentityRole<Guid>(name.Trim()) { Id = Guid.NewGuid() };
        return Failed(await _roleManager.CreateAsync(role)) ?? Result.Success(ToDto(table, role));
    }

    private async Task<Result<AdminDbRowDto>> UpdateRoleAsync(DbTable table, IdentityRole<Guid> role, Dictionary<DbColumn, object?> changes)
    {
        if (IsBuiltIn(role)) return Forbidden<AdminDbRowDto>("Built-in roles can't be renamed.");
        if (changes.GetValueOrDefault(table.Find("Name")!) is not string name) return Invalid<AdminDbRowDto>("Name is required.");
        role.Name = name.Trim();
        return Failed(await _roleManager.UpdateAsync(role)) ?? Result.Success(ToDto(table, role));
    }

    /// Gives a user a role. With current, replaces that one: a UserRoles row is nothing but its
    /// key, so changing it means removing the old row and adding the new.
    private async Task<Result<AdminDbRowDto>> SetUserRoleAsync(
        Guid actorId, DbTable table, IdentityUserRole<Guid>? current, Dictionary<DbColumn, object?> changes)
    {
        var next = new IdentityUserRole<Guid>
        {
            UserId = current?.UserId ?? (Guid)changes[table.Find("UserId")!]!,
            RoleId = (Guid)changes[table.Find("RoleId")!]!
        };
        if (next.UserId == actorId) return Forbidden<AdminDbRowDto>("You can't change your own roles.");
        if (await _dbContext.UserRoles.AnyAsync(r => r.UserId == next.UserId && r.RoleId == next.RoleId))
        {
            return Result.Failure<AdminDbRowDto>("This user already has that role.", "DUPLICATE");
        }

        if (current is not null) _dbContext.UserRoles.Remove(current);
        _dbContext.UserRoles.Add(next);
        await _dbContext.SaveChangesAsync();
        await RefreshAccessAsync(next.UserId);
        return Result.Success(ToDto(table, next));
    }

    /// Roles are baked into access tokens, so the outstanding ones have to stop working.
    private async Task RefreshAccessAsync(Guid userId)
    {
        if (await _userManager.FindByIdAsync(userId.ToString()) is { } user) await _userManager.UpdateSecurityStampAsync(user);
    }

    private static bool IsBuiltIn(IdentityRole<Guid> role) => RoleNames.All.Contains(role.Name, StringComparer.OrdinalIgnoreCase);

    private static bool IsEmail(string email) => new EmailAddressAttribute().IsValid(email.Trim());

    private static Result<AdminDbRowDto>? Failed(IdentityResult result) =>
        result.Succeeded ? null : Invalid<AdminDbRowDto>(string.Join(" ", result.Errors.Select(e => e.Description)));

    // ---- Shared plumbing ----

    /// Runs a change in one transaction, so a step that fails part-way leaves nothing behind,
    /// and turns what the database rejects into a message the admin can act on.
    private async Task<Result<T>> SaveAsync<T>(Func<Task<Result<T>>> change)
    {
        try
        {
            await using var transaction = _dbContext.Database.IsRelational() ? await _dbContext.Database.BeginTransactionAsync() : null;
            var result = await change();
            if (result.IsFailure) _dbContext.ChangeTracker.Clear();
            else if (transaction is not null) await transaction.CommitAsync();
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            _dbContext.ChangeTracker.Clear();
            return Result.Failure<T>("This row was changed by someone else just now. Reload and try again.", "CONFLICT");
        }
        catch (DbUpdateException ex)
        {
            _dbContext.ChangeTracker.Clear();
            _logger.LogWarning(ex, "The database rejected a super-admin change");
            return ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } duplicate
                ? Result.Failure<T>(DescribeDuplicate(duplicate.ConstraintName), "DUPLICATE")
                : Result.Failure<T>("The database rejected this change. Check the values and try again.", "SAVE_FAILED");
        }
    }

    private string DescribeDuplicate(string? constraint)
    {
        var index = _tables.SelectMany(t => t.Entity.GetIndexes()).FirstOrDefault(i => i.GetDatabaseName() == constraint);
        return index is null
            ? "Another row already has these values."
            : $"Another row already has the same {string.Join(" and ", index.Properties.Select(p => p.Name))}.";
    }

    private static string? Parse(
        DbTable table, IReadOnlyDictionary<string, JsonElement> values, bool isCreate, out Dictionary<DbColumn, object?> changes)
    {
        var parsed = changes = [];
        foreach (var (name, json) in values)
        {
            if (table.Find(name) is not { } column) return $"{table.Name} has no column named {name}.";
            if (!(isCreate ? column.CanCreate : column.CanUpdate)) return $"{name} is managed by the system and can't be set.";
            if (DbValues.TryParse(column, json, out var value) is { } error) return error;
            parsed[column] = value;
        }

        if (!isCreate) return null;
        return table.Columns.FirstOrDefault(c => c.IsRequired && !parsed.ContainsKey(c)) is { } missing ? $"{missing.Name} is required." : null;
    }

    /// Most links have no foreign key in the database, so nothing else would catch a wrong id.
    private async Task<string?> CheckReferencesAsync(Dictionary<DbColumn, object?> changes)
    {
        foreach (var (column, value) in changes)
        {
            if (column.References is null || value is null) continue;
            var target = _tables.First(t => t.Name == column.References);
            if (await _dbContext.FindAsync(target.Entity.ClrType, value) is null) return $"{column.Name}: no row in {target.Name} has this id.";
        }

        return null;
    }

    /// Column order as in the database itself. The model only knows its own order, which is
    /// what the in-memory dev database falls back to.
    private async Task<Dictionary<string, int>> ColumnPositionsAsync()
    {
        if (!_dbContext.Database.IsRelational()) return [];

        var names = await _dbContext.Database.SqlQueryRaw<string>(
            """
            SELECT table_name || '.' || column_name AS "Value" FROM information_schema.columns
            WHERE table_schema = current_schema() ORDER BY table_name, ordinal_position
            """).ToListAsync();
        return names.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i);
    }

    private DbTable? FindTable(string name) => _tables.FirstOrDefault(t => t.Name == name);

    private async Task<object?> FindRowAsync(DbTable table, string key) =>
        table.ParseKey(key) is { } ids ? await _dbContext.FindAsync(table.Entity.ClrType, ids) : null;

    private static AdminDbRowDto ToDto(DbTable table, object row) => new(
        table.KeyOf(row), table.LabelOf(row),
        table.Columns.ToDictionary(c => c.Name, c => DbValues.ToJson(c, c.Read(row))));

    private static Result<T> UnknownTable<T>() => Result.Failure<T>("There is no such table.", "TABLE_NOT_FOUND");
    private static Result<T> UnknownRow<T>() => Result.Failure<T>("This row no longer exists.", "ROW_NOT_FOUND");
    private static Result<T> ReadOnly<T>(DbTable table) => Forbidden<T>($"{table.Name} is read-only.");
    private static Result<T> Forbidden<T>(string message) => Result.Failure<T>(message, "FORBIDDEN");
    private static Result<T> Invalid<T>(string message) => Result.Failure<T>(message, "VALIDATION_ERROR");
}
