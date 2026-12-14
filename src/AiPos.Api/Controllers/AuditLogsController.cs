using System.Text;
using AiPos.Api.Infrastructure;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/audit-logs")]
public sealed class AuditLogsController(AppDbContext db, ICurrentUser me) : ControllerBase
{
    [HttpGet, HasPermission(Perms.AuditLogsView)]
    public async Task<PagedResult<AuditLogDto>> List(
        [FromQuery] string? entityName, [FromQuery] string? entityId, [FromQuery] Guid? userId,
        [FromQuery] AuditAction? action, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var q = Filter(entityName, entityId, userId, action, from, to);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AuditLogDto(a.Id, a.Timestamp, a.UserId, a.UserName, a.Action,
                a.EntityName, a.EntityId, a.OldValues, a.NewValues, a.IpAddress))
            .ToListAsync(ct);

        return new PagedResult<AuditLogDto>(items, page, pageSize, total);
    }

    /// <summary>CSV export (max 50,000 rows).</summary>
    [HttpGet("export"), HasPermission(Perms.AuditLogsExport)]
    public async Task<IActionResult> Export(
        [FromQuery] string? entityName, [FromQuery] string? entityId, [FromQuery] Guid? userId,
        [FromQuery] AuditAction? action, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var rows = await Filter(entityName, entityId, userId, action, from, to)
            .OrderByDescending(a => a.Id).Take(50_000).ToListAsync(ct);

        var sb = new StringBuilder("Timestamp,User,Action,Entity,EntityId,IP,OldValues,NewValues\n");
        foreach (var a in rows)
            sb.AppendLine(string.Join(',', Csv(a.Timestamp.ToString("u")), Csv(a.UserName), Csv(a.Action.ToString()),
                Csv(a.EntityName), Csv(a.EntityId), Csv(a.IpAddress), Csv(a.OldValues), Csv(a.NewValues)));

        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv", $"audit-log-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    private IQueryable<AuditLog> Filter(string? entityName, string? entityId, Guid? userId, AuditAction? action, DateTime? from, DateTime? to)
    {
        // AuditLog is not a TenantEntity, so tenant isolation is applied here explicitly.
        var tenantId = me.TenantId ?? Guid.Empty;
        var q = db.AuditLogs.AsNoTracking().Where(a => a.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(entityName)) q = q.Where(a => a.EntityName == entityName);
        if (!string.IsNullOrWhiteSpace(entityId)) q = q.Where(a => a.EntityId == entityId);
        if (userId is Guid uid) q = q.Where(a => a.UserId == uid);
        if (action is AuditAction act) q = q.Where(a => a.Action == act);
        if (from is DateTime f) q = q.Where(a => a.Timestamp >= f);
        if (to is DateTime t) q = q.Where(a => a.Timestamp <= t);
        return q;
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        // Guard against CSV formula injection in Excel.
        if ("=+-@".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
