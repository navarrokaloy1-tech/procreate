using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Auth;
using ProCreateApi.Services.Billing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Controllers;

/// <summary>
/// The counter's own view of a visit: every service the patient was given,
/// what each was charged at, and what each has been paid.
///
/// The cashier could already take money against a visit, but only as a lump
/// sum — there was nowhere to say which of the four things on it the payment
/// was for. And a consultation could not be paid for at all, because a visit's
/// total was the sum of its tests and a consultation is not one. Both are
/// answered here: any service in the catalogue can be put on a visit as a
/// charge, and a payment names the lines it settles.
/// </summary>
[ApiController]
[Route("api/cashier")]
// The cashier role was folded into the secretary, which was already named
// here, so a merged account loses nothing by the merge.
[Authorize(Roles = Roles.Admin + "," + Roles.Secretary + "," + Roles.Staff)]
public class CashierController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;

    public CashierController(AppDbContext db, AuditTrail audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// Visits with something to settle, newest first. Defaults to the ones
    /// that still owe money, because that is what a cashier is looking at;
    /// `status=all` shows the settled ones too, for finding a receipt.
    /// </summary>
    [HttpGet("visits")]
    public async Task<IActionResult> GetVisits(
        [FromQuery] string? query,
        [FromQuery] string? status,
        [FromQuery] DateTime? date,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        var visits = _db.Visits
            .Include(v => v.Patient)
            .Include(v => v.LabOrders).ThenInclude(o => o.LabTest)
            .Include(v => v.Charges)
            .Where(v => v.Status != "Cancelled");

        if (date is not null)
            visits = visits.Where(v => v.VisitDate.Date == date.Value.Date);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLower();
            visits = visits.Where(v =>
                v.VisitCode.ToLower().Contains(term) ||
                v.Patient.PatientCode.ToLower().Contains(term) ||
                (v.Patient.FirstName + " " + v.Patient.LastName).ToLower().Contains(term));
        }

        // "Unsettled" is the default and is read off the stored status rather
        // than computed, so the list agrees with what every other screen says
        // about the same visit.
        if (!string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            visits = visits.Where(v => v.PaymentStatus != "Paid");

        var total = await visits.CountAsync();

        var rows = await visits
            .OrderByDescending(v => v.VisitDate)
            .ThenByDescending(v => v.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return Ok(new { total, page, pageSize, data = rows.Select(Describe) });
    }

    /// <summary>One visit and its lines, for the screen the cashier works in.</summary>
    [HttpGet("visits/{id:int}")]
    public async Task<IActionResult> GetVisit(int id)
    {
        var visit = await LoadAsync(id);
        return visit is null ? NotFound(new { message = "Consultation not found." }) : Ok(Describe(visit));
    }

    /// <summary>
    /// Puts a service on a visit as a charge — the consultation fee, a
    /// procedure, anything on the services list. The price and the name are
    /// copied onto the line, so retiring or repricing the service later
    /// leaves every visit already charged for it reading as it was.
    /// </summary>
    [HttpPost("visits/{id:int}/charges")]
    public async Task<IActionResult> AddCharge(int id, [FromBody] AddChargeRequest req)
    {
        var visit = await LoadAsync(id);
        if (visit is null) return NotFound(new { message = "Consultation not found." });

        if (visit.Status == "Cancelled")
            return BadRequest(new { message = "Cannot charge a cancelled consultation." });

        var charge = new VisitCharge
        {
            VisitId = visit.Id,
            CreatedBy = User.DisplayName()
        };

        if (req.ProductId is int productId)
        {
            var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == productId);
            if (product is null) return BadRequest(new { message = "That service is not on the list." });

            charge.ProductId = product.Id;
            charge.Description = product.Name;
            charge.ChargedAmount = req.Amount ?? product.Price;
        }
        else
        {
            // A one-off line. The counter does take money for things that are
            // not in the catalogue, and refusing them would only send the
            // amount somewhere the system cannot see it.
            if (string.IsNullOrWhiteSpace(req.Description))
                return BadRequest(new { message = "Name what the charge is for." });

            charge.Description = req.Description.Trim();
            charge.ChargedAmount = req.Amount ?? 0;
        }

        if (charge.ChargedAmount < 0)
            return BadRequest(new { message = "A charge cannot be negative." });

        // Snapshotted before the line is tracked: EF puts a new charge on
        // visit.Charges itself, and adding it again by hand would count it
        // twice in the visit's total.
        var lines = VisitCharges.AllLines(visit);
        lines.Add(charge);

        _db.VisitCharges.Add(charge);
        VisitCharges.Recompute(visit, lines);

        await _db.SaveChangesAsync();
        return Ok(Describe(visit));
    }

    /// <summary>
    /// Takes a charge off a visit. Cancelled rather than deleted: money may
    /// have been collected against it, and the receipt that took it has to go
    /// on pointing at something. Anything paid on the line returns to the
    /// visit as credit.
    /// </summary>
    [HttpDelete("charges/{chargeId:int}")]
    public async Task<IActionResult> CancelCharge(int chargeId, [FromBody] CancelChargeRequest? req)
    {
        var charge = await _db.VisitCharges.FirstOrDefaultAsync(c => c.Id == chargeId);
        if (charge is null) return NotFound(new { message = "Charge not found." });

        if (charge.CancelledAt is not null)
            return BadRequest(new { message = "That charge has already been taken off." });

        var visit = await LoadAsync(charge.VisitId);
        if (visit is null) return NotFound(new { message = "Consultation not found." });

        var wasPaid = charge.AmountPaid;

        charge.CancelledAt = DateTime.UtcNow;
        charge.CancelledBy = User.DisplayName();
        charge.CancelReason = req?.Reason?.Trim() ?? string.Empty;

        VisitCharges.Recompute(visit, VisitCharges.AllLines(visit));

        // Taking off a line that had been paid for moves money. That is a
        // decision somebody made, so it is written down with their name on it
        // rather than only showing up as the visit's credit changing.
        if (wasPaid > 0)
        {
            _audit.Record(
                User, AuditEntities.VisitCharge, charge.Id, AuditActions.Overridden,
                $"Took {charge.Description} off {visit.VisitCode} with {wasPaid:N2} already paid "
                    + $"on it. The money stays on the consultation as credit."
                    + (charge.CancelReason.Length > 0 ? $" Reason: {charge.CancelReason}" : string.Empty),
                visit.PatientId);
        }

        await _db.SaveChangesAsync();
        return Ok(Describe(visit));
    }

    /// <summary>
    /// The services a cashier can put on a visit. Everything active in the
    /// catalogue, because a clinic charges for more than it can order.
    /// </summary>
    [HttpGet("services")]
    public async Task<IActionResult> GetServices()
    {
        var products = await _db.Products
            .Where(p => p.IsActive)
            .OrderBy(p => p.Category).ThenBy(p => p.Name)
            .Select(p => new { p.Id, p.Code, p.Name, p.Category, p.Price })
            .ToListAsync();

        return Ok(new { data = products });
    }

    // ------------------------------------------------------------------
    // Shaping
    // ------------------------------------------------------------------

    private Task<Visit?> LoadAsync(int id) =>
        _db.Visits
            .Include(v => v.Patient)
            .Include(v => v.LabOrders).ThenInclude(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(v => v.Charges)
            .FirstOrDefaultAsync(v => v.Id == id);

    private static object Describe(Visit visit)
    {
        var lines = VisitCharges.AllLines(visit);

        return new
        {
            visit.Id,
            visit.VisitCode,
            visit.VisitDate,
            visit.Purpose,
            visit.Status,
            patientId = visit.PatientId,
            patientCode = visit.Patient?.PatientCode ?? string.Empty,
            patientName = visit.Patient is null
                ? string.Empty
                : $"{visit.Patient.FirstName} {visit.Patient.LastName}".Trim(),
            total = visit.TotalAmount,
            paid = visit.AmountPaid,
            credit = visit.UnallocatedCredit,
            balance = Math.Max(VisitCharges.Balance(visit), 0),
            paymentStatus = visit.PaymentStatus,
            settled = VisitCharges.IsSettled(visit),
            lines = PaymentAllocator.InSpendingOrder(lines).Select(DescribeLine).ToList(),
            cancelledLines = lines.Where(l => l.IsCancelled).Select(DescribeLine).ToList()
        };
    }

    private static object DescribeLine(IChargeLine line) => new
    {
        kind = line.Kind,
        id = line.Id,
        description = line.LineDescription,
        category = line is LabOrder order
            ? order.LabTest?.Category?.Department ?? string.Empty
            : (line as VisitCharge)?.Product?.Category ?? "Service",
        charged = line.ChargedAmount,
        paid = line.AmountPaid,
        balance = PaymentAllocator.BalanceOf(line),
        settled = PaymentAllocator.IsPaidFor(line),
        cancelled = line.IsCancelled,
        // A test cannot be taken off here once the lab has started on it; a
        // service line can always come off, because nothing was performed.
        removable = line is VisitCharge
            || (line is LabOrder o && o.Status == "Ordered" && o.CollectedAt is null),
        status = line is LabOrder lab ? lab.Status : string.Empty
    };
}

public record AddChargeRequest(int? ProductId, string? Description, decimal? Amount);

public record CancelChargeRequest(string? Reason);
