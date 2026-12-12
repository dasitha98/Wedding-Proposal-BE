using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services.Database;

/// The tables and columns behind the super-admin database pages, read from the EF model: a new
/// entity or column shows up by itself. Only the exceptions are spelled out here.
internal static class DbSchema
{
    private const string Users = "Users";
    private const string Roles = "Roles";
    private const string UserRoles = "UserRoles";
    private const string Profiles = "Profiles";

    /// The audit trail records what super admins do, so it can't be edited by them either.
    private static readonly HashSet<string> ReadOnlyTables = ["AdminAuditLogs"];

    private static readonly Dictionary<string, string> Notes = new()
    {
        ["AdminAuditLogs"] = "Read-only: the audit log records every admin change, so its entries can't be added, edited or deleted.",
        [Users] = "Deleting a user also deletes their profile, requests, conversations, sessions and memberships. Type a new password in PasswordHash to change it; it is stored hashed.",
        [Roles] = "SuperAdmin, Admin and User are built in and can't be renamed or deleted. Other roles have no effect in the app.",
        [UserRoles] = "You can't change your own roles. A member's new roles apply the next time their session refreshes.",
        [Profiles] = "If a member has subscriptions, those decide IsGold and a value set here is overwritten.",
        ["Payments"] = "Editing Status here does not activate Gold or notify the member. To approve or reject a bank slip, use the Payments page.",
        ["Advertisements"] = "Use the Advertisements page instead where you can: it uploads images and checks that links are web addresses, which edits here don't.",
        ["Subscriptions"] = "Saving or deleting a subscription updates the member's Gold status straight away.",
        ["RefreshTokens"] = "Deleting a row ends that session. A row added here can't be used to sign in, because its token is random and never shown.",
        ["PasswordResetOtps"] = "Codes are stored hashed. A row added here gets a random code that is never shown.",
        ["EmailVerificationOtps"] = "Codes are stored hashed. A row added here gets a random code that is never shown.",
    };

    /// Kept in step by Identity, or derived from Email; never written directly.
    private static readonly HashSet<string> ManagedColumns =
        ["Users.UserName", "Users.NormalizedUserName", "Users.NormalizedEmail", "Roles.NormalizedName"];

    /// Not nullable, but with a sensible starting value, so optional when creating a row.
    private static readonly HashSet<string> DefaultedColumns =
        ["CreatedAt", "UpdatedAt", "SentAt", "SessionStartedAt", "DeclineCount", "AccessFailedCount", "Order"];

    /// Where nullability alone gives the wrong answer: Identity's columns are all nullable, and
    /// a new profile gets defaults for everything else.
    private static readonly Dictionary<string, HashSet<string>> RequiredOverrides = new()
    {
        [Users] = ["Email", "FirstName", "PasswordHash"],
        [Roles] = ["Name"],
        [Profiles] = ["UserId", "FirstName", "DateOfBirth"],
    };

    public static IReadOnlyList<DbTable> Read(IModel model) =>
        model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.GetTableName() is not null)
            .Select(ReadTable)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    private static DbTable ReadTable(IEntityType entity)
    {
        var name = entity.GetTableName()!;
        var store = StoreObjectIdentifier.Table(name, entity.GetSchema());

        var columns = entity.GetProperties()
            .Where(p => p.PropertyInfo is not null)
            .OrderByDescending(p => p.IsPrimaryKey())
            .Select(p => ReadColumn(name, p, owner: null, store))
            // Value objects (Profile.BasicInfo…) live in their owner's table as BasicInfo_Race etc.
            .Concat(entity.GetNavigations()
                .Where(n => n.TargetEntityType.IsOwned() && !n.IsCollection)
                .SelectMany(n => n.TargetEntityType.GetProperties()
                    .Where(p => !p.IsPrimaryKey() && p.PropertyInfo is not null)
                    .Select(p => ReadColumn(name, p, n.PropertyInfo, store))))
            .ToList();

        return new DbTable(name, entity, columns, ReadOnlyTables.Contains(name), Notes.GetValueOrDefault(name));
    }

    private static DbColumn ReadColumn(string table, IProperty property, PropertyInfo? owner, StoreObjectIdentifier store)
    {
        var name = property.GetColumnName(store) ?? (owner is null ? property.Name : $"{owner.Name}_{property.Name}");
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        var isKey = property.IsPrimaryKey();
        var isPassword = table == Users && name == "PasswordHash";

        // By name rather than a fixed list, so a credential column added later is masked by default.
        var isSecret = new[] { "Hash", "Token", "Stamp", "Secret" }.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));

        var isManaged = !isPassword && (isSecret || property.IsConcurrencyToken || ManagedColumns.Contains($"{table}.{name}"));
        var isLinkKey = isKey && table == UserRoles; // the only key made of real data rather than a generated id

        var canCreate = !isManaged && (!isKey || isLinkKey);
        var isRequired = canCreate && (RequiredOverrides.TryGetValue(table, out var required)
            ? required.Contains(name)
            : !property.IsNullable && type != typeof(bool) && type != typeof(List<string>) && !DefaultedColumns.Contains(name));

        return new DbColumn(
            name, property, owner, type,
            Kind: isPassword ? "password" : KindOf(type, property.GetMaxLength()),
            isKey, isRequired, isSecret, canCreate,
            CanUpdate: !isManaged && (!isKey || (isLinkKey && name == "RoleId")),
            References: type == typeof(Guid) && !(isKey && !isLinkKey) ? ReferencedTable(name) : null);
    }

    private static string KindOf(Type type, int? maxLength) =>
        type.IsEnum ? "enum"
        : type == typeof(string) ? maxLength > 256 ? "text" : "string"
        : type == typeof(bool) ? "boolean"
        : type == typeof(int) ? "integer"
        : type == typeof(decimal) ? "decimal"
        : type == typeof(Guid) ? "guid"
        : type == typeof(DateOnly) ? "date"
        : type == typeof(DateTime) || type == typeof(DateTimeOffset) ? "datetime"
        : type == typeof(List<string>) ? "list"
        : throw new NotSupportedException($"The database pages can't edit a {type.Name} column yet.");

    /// Most links in this schema are plain ids without a foreign key, so they go by name.
    private static string? ReferencedTable(string column) => column switch
    {
        "UserAId" or "UserBId" => Users,
        _ when column.EndsWith("UserId", StringComparison.Ordinal) => Users,
        _ when column.EndsWith("ProfileId", StringComparison.Ordinal) => Profiles,
        "RoleId" => Roles,
        "ConversationId" => "Conversations",
        "MessageId" => "Messages",
        "PaymentId" => "Payments",
        "SubscriptionId" => "Subscriptions",
        _ => null
    };
}

internal sealed record DbTable(string Name, IEntityType Entity, IReadOnlyList<DbColumn> Columns, bool IsReadOnly, string? Note)
{
    public DbColumn? Find(string column) => Columns.FirstOrDefault(c => c.Name == column);

    public string KeyOf(object entity) => string.Join('_', Columns.Where(c => c.IsKey).Select(c => c.Read(entity)));

    /// The primary-key values in a row key from a URL, or null if it isn't a valid one.
    public object[]? ParseKey(string key)
    {
        var parts = key.Split('_');
        if (parts.Length != Columns.Count(c => c.IsKey)) return null;

        var ids = new object[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!Guid.TryParse(parts[i], out var id)) return null;
            ids[i] = id;
        }

        return ids;
    }

    /// A human-readable name for the row, for pickers and confirmation dialogs.
    public string LabelOf(object entity)
    {
        string? Text(string column) => Find(column) is { IsSecret: false } c ? c.Read(entity)?.ToString() : null;

        var fullName = $"{Text("FirstName")} {Text("LastName")}".Trim();
        var label = Name switch
        {
            "Users" => $"{fullName} ({Text("Email")})".Trim(),
            "Profiles" => fullName,
            _ => Text("Name") ?? Text("OrderReference") ?? Text("ReportedName") ?? Text("Title") ?? Text("Email")
        };
        return string.IsNullOrWhiteSpace(label) ? KeyOf(entity) : label;
    }
}

/// Owner is the value object the column belongs to (Profile.BasicInfo), or null when it is a
/// property of the entity itself. Entities keep their setters private so features go through
/// their methods; this raw editor is the deliberate exception and writes through reflection.
internal sealed record DbColumn(
    string Name, IProperty Property, PropertyInfo? Owner, Type Type, string Kind,
    bool IsKey, bool IsRequired, bool IsSecret, bool CanCreate, bool CanUpdate, string? References)
{
    public object? Read(object entity) => Property.PropertyInfo!.GetValue(Target(entity));

    public void Write(object entity, object? value) => Property.PropertyInfo!.SetValue(Target(entity), value);

    private object Target(object entity) => Owner is null ? entity : Owner.GetValue(entity)!;
}
