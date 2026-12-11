using System.Text.Json;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Admin.Application.Interfaces;

/// Direct view of every database table for super admins.
public interface IAdminDatabaseService
{
    Task<IReadOnlyList<AdminDbTableDto>> ListTablesAsync();
    Task<Result<AdminPagedResponse<AdminDbRowDto>>> ListRowsAsync(string table, AdminDbRowListRequest request);
    Task<Result<AdminDbRowDto>> GetRowAsync(string table, string key);
    Task<Result<AdminDbRowDto>> CreateRowAsync(Guid actorId, string table, IReadOnlyDictionary<string, JsonElement> values);
    Task<Result<AdminDbRowDto>> UpdateRowAsync(Guid actorId, string table, string key, IReadOnlyDictionary<string, JsonElement> values);
    Task<Result> DeleteRowAsync(Guid actorId, string table, string key);
}
