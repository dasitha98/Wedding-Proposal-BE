using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Admin.Domain.Entities;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Admin.Presentation;

/// Put on an admin controller to record every successful change it makes (any non-GET action
/// that returns 2xx) in AdminAuditLogs. Doing it here rather than in each service means a new
/// admin endpoint is audited automatically, and failed/rejected attempts are never logged as
/// if they had happened.
[AttributeUsage(AttributeTargets.Class)]
public sealed class AdminAuditedAttribute : TypeFilterAttribute
{
    public AdminAuditedAttribute() : base(typeof(AdminAuditFilter))
    {
    }
}

public sealed class AdminAuditFilter : IAsyncActionFilter
{
    private const string DatabaseController = "AdminDatabase";
    private static readonly string[] IdRouteKeys = ["id", "conversationId", "profileId", "key"];

    private readonly AppDbContext _dbContext;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger<AdminAuditFilter> _logger;

    public AdminAuditFilter(AppDbContext dbContext, IOptions<JsonOptions> jsonOptions, ILogger<AdminAuditFilter> logger)
    {
        _dbContext = dbContext;
        _jsonOptions = jsonOptions.Value.JsonSerializerOptions;
        _logger = logger;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (HttpMethods.IsGet(context.HttpContext.Request.Method) || HttpMethods.IsHead(context.HttpContext.Request.Method))
        {
            await next();
            return;
        }

        var descriptor = context.ActionDescriptor as ControllerActionDescriptor;
        var controller = descriptor?.ControllerName ?? "Admin";
        var entityId = IdRouteKeys
            .Select(k => context.RouteData.Values.TryGetValue(k, out var v) && Guid.TryParse(v?.ToString(), out var g) ? g : (Guid?)null)
            .FirstOrDefault(g => g.HasValue);

        // Resolved before the action runs, so a delete still records what was deleted.
        var table = controller == DatabaseController ? context.RouteData.Values["table"]?.ToString() : null;
        var targetLabel = entityId is { } before ? await ResolveLabelAsync(controller, table, before) : table;
        var details = SerializeArguments(context.ActionArguments);

        var executed = await next();
        if (executed.Exception is not null && !executed.ExceptionHandled) return;

        var statusCode = executed.Result switch
        {
            ObjectResult o => o.StatusCode ?? StatusCodes.Status200OK,
            StatusCodeResult s => s.StatusCode,
            _ => context.HttpContext.Response.StatusCode
        };
        if (statusCode is < 200 or >= 300) return;

        // Creates have no id in the route — take it from the response body (ApiResponse.Data.Id).
        if (entityId is null && executed.Result is ObjectResult { Value: { } body })
        {
            var data = body.GetType().GetProperty("Data")?.GetValue(body);
            var createdKey = data?.GetType().GetProperty(table is null ? "Id" : "Key")?.GetValue(data)?.ToString();
            if (Guid.TryParse(createdKey, out var createdId))
            {
                entityId = createdId;
                targetLabel = await ResolveLabelAsync(controller, table, createdId);
            }
        }

        try
        {
            var actorId = Guid.TryParse(context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
            var actorEmail = await _dbContext.Users.Where(u => u.Id == actorId).Select(u => u.Email).FirstOrDefaultAsync()
                ?? context.HttpContext.User.FindFirstValue(ClaimTypes.Email)
                ?? "unknown";

            _dbContext.AdminAuditLogs.Add(AdminAuditLog.Create(
                actorId,
                actorEmail,
                $"{controller}.{descriptor?.ActionName ?? "Unknown"}",
                context.HttpContext.Request.Method,
                context.HttpContext.Request.Path.Value ?? string.Empty,
                entityId,
                targetLabel,
                details,
                context.HttpContext.Connection.RemoteIpAddress?.ToString()));
            await _dbContext.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // The change itself already succeeded; a failed audit write must not turn it into an error.
            _logger.LogError(ex, "Failed to write admin audit log for {Controller}.{Action}", controller, descriptor?.ActionName);
        }
    }

    private async Task<string?> ResolveLabelAsync(string controller, string? table, Guid id)
    {
        if (table is null) return await ResolveLabelAsync(controller, id);

        // The database pages edit any table: "Users: a@b.com", or just the table's name.
        var row = await ResolveLabelAsync($"Admin{table}", id);
        return row is null ? table : $"{table}: {row}";
    }

    private async Task<string?> ResolveLabelAsync(string controller, Guid id) => controller switch
    {
        "AdminUsers" => await _dbContext.Users.Where(u => u.Id == id).Select(u => u.Email).FirstOrDefaultAsync(),
        "AdminProfiles" => await _dbContext.Profiles.Where(p => p.Id == id).Select(p => p.FirstName + " " + p.LastName).FirstOrDefaultAsync(),
        "AdminAdvertisements" => await _dbContext.Advertisements.Where(a => a.Id == id).Select(a => a.Advertiser + ": " + a.Headline).FirstOrDefaultAsync(),
        "AdminReports" => await _dbContext.Reports.Where(r => r.Id == id).Select(r => "Report on " + r.ReportedName).FirstOrDefaultAsync(),
        _ => null
    };

    /// The non-id action arguments (i.e. the request body/query DTOs) as JSON, with anything
    /// that looks like a password replaced — passwords must never land in the audit trail.
    private string? SerializeArguments(IDictionary<string, object?> arguments)
    {
        var payload = arguments
            .Where(a => a.Value is not null and not Guid and not CancellationToken)
            .ToDictionary(a => a.Key, a => a.Value);
        if (payload.Count == 0) return null;

        try
        {
            var node = JsonSerializer.SerializeToNode(payload, _jsonOptions);
            Redact(node);
            return node?.ToJsonString();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not serialize admin action arguments for the audit log");
            return null;
        }
    }

    private static void Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (key.Contains("password", StringComparison.OrdinalIgnoreCase)) obj[key] = "[redacted]";
                    else Redact(obj[key]);
                }
                break;
            case JsonArray array:
                foreach (var item in array) Redact(item);
                break;
        }
    }
}
