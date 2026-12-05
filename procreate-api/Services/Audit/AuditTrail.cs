using System.Security.Claims;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Auth;

namespace ProCreateApi.Services.Audit;

/// <summary>
/// Writes the trail of who changed which clinical record.
///
/// One chokepoint rather than a line in each controller, so every entry
/// carries the same fields and every one of them reads the acting account
/// from the validated token - never from the request body.
///
/// Entries are staged on the context, not saved: the caller commits, so the
/// change and its audit row land in the same SaveChanges and a failed write
/// cannot leave a record of something that never happened.
/// </summary>
public class AuditTrail
{
    private readonly AppDbContext _db;

    public AuditTrail(AppDbContext db) => _db = db;

    public AuditLog Record(
        ClaimsPrincipal user,
        string entityType,
        int entityId,
        string action,
        string details,
        int? patientId = null)
    {
        var entry = new AuditLog
        {
            EntityType = entityType,
            EntityId = entityId,
            PatientId = patientId,
            Action = action,
            PerformedByUserId = user.Id(),
            PerformedBy = user.DisplayName(),
            PerformedByRole = user.Role(),
            Details = details,
            CreatedAt = DateTime.UtcNow
        };

        _db.AuditLogs.Add(entry);
        return entry;
    }
}
