using System.Security.Claims;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Backups;

/// <summary><c>/backups/files/{name}</c>: downloads a backup from the backups folder. Admins only, and each download is recorded.</summary>
public static class BackupEndpoints
{
    public static void MapBackupEndpoints(this WebApplication app)
    {
        app.MapGet("/backups/files/{name}", (HttpContext http, string name, BackupService backups, UserStore users, ServerAudit audit) =>
        {
            if (users.Find(http.User.FindFirstValue(ClaimTypes.NameIdentifier)) is not { IsAdmin: true, Disabled: false } me) return Results.Forbid();
            if (backups.PathOf(name) is not { } path) return Results.NotFound();
            audit.Record(AuditEvents.System, AuditEvents.BackupDownloaded, AuditActor.Of(me, "web", AuditActor.AddressOf(http)), name);
            return Results.File(path, "application/octet-stream", name, enableRangeProcessing: true);
        });
    }
}
