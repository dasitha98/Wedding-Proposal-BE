using System.Text.Json;

namespace Wedding_Proposal_BE.Features.Admin.Application.DTOs;

/// One database table, described from the EF model so it always matches the real schema.
public record AdminDbTableDto(
    string Name,
    int RowCount,
    bool IsReadOnly,
    /// Anything a super admin should know before editing this table. Null for most tables.
    string? Note,
    IReadOnlyList<AdminDbColumnDto> Columns);

public record AdminDbColumnDto(
    string Name,
    /// The database column type, e.g. "character varying(50)".
    string DbType,
    /// Which editor to show: string, text, integer, decimal, boolean, datetime, date, guid, enum, list or password.
    string Kind,
    bool IsKey,
    bool IsNullable,
    /// Must be given (and not blank) when creating a row.
    bool IsRequired,
    /// Credential material: only ever returned masked.
    bool IsSecret,
    bool CanCreate,
    bool CanUpdate,
    int? MaxLength,
    /// The allowed values of an enum column.
    IReadOnlyList<string>? Options,
    /// The table this column points at, e.g. "Users" for a UserId.
    string? References);

/// Key identifies the row in URLs: its primary key, or both halves joined by "_" for UserRoles.
public record AdminDbRowDto(string Key, string Label, IReadOnlyDictionary<string, object?> Values);

public class AdminDbRowListRequest : AdminListRequest
{
    public string? Sort { get; set; }
    public bool Desc { get; set; }
}

/// Column name → value. Columns left out keep their current value (or default, on create).
public class AdminDbRowWriteRequest
{
    public Dictionary<string, JsonElement> Values { get; set; } = [];
}
