using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Billing;
using ProCreateApi.Services.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class BillingController : ControllerBase
{
    private readonly AppDbContext _db;
    public BillingController(AppDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var query = _db.Bills.Include(b => b.Visit).ThenInclude(v => v.Patient).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status);
        var total = await query.CountAsync();
        var bills = await query.OrderByDescending(b => b.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var data = bills.Select(b => new
        {
            b.Id,
            b.BillNumber,
            visitCode = b.Visit.VisitCode,
            patientName = $"{b.Visit.Patient.FirstName} {b.Visit.Patient.LastName}".Trim(),
            totalAmount = b.Total,
            discountAmount = b.Discount,
            netAmount = b.Total,
            b.AmountPaid,
            changeAmount = b.Change,
            b.PaymentMethod,
            b.Status,
            b.TakenBy,
            b.CreatedAt
        });
        return Ok(new { total, page, pageSize, data });
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var bill = await _db.Bills.Include(b => b.Visit).ThenInclude(v => v.Patient)
            .Include(b => b.Visit).ThenInclude(v => v.LabOrders).ThenInclude(o => o.LabTest)
            .Include(b => b.Visit).ThenInclude(v => v.Charges)
            .Include(b => b.Items)
            .FirstOrDefaultAsync(b => b.Id == id);
        return bill is null ? NotFound() : Ok(bill);
    }

    /// <summary>
    /// Takes a payment against a visit and records what it bought.
    ///
    /// The cashier may name the lines the payment settles, in the order they
    /// picked them. Money that reaches no named line falls through to the
    /// rest of the visit, oldest charge first, and anything still over stays
    /// on the visit as credit.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBillRequest req)
    {
        var visit = await _db.Visits
            .Include(v => v.LabOrders).ThenInclude(o => o.LabTest)
            .Include(v => v.Charges)
            .FirstOrDefaultAsync(v => v.Id == req.VisitId);
        if (visit is null) return NotFound("Visit not found");

        var lines = VisitCharges.AllLines(visit);

        // What each line had been paid before this payment, so the receipt can
        // say what this one bought rather than what the visit has bought.
        var paidBefore = PaymentAllocator.Snapshot(lines);

        var count = await _db.Bills.CountAsync();

        // What the visit's live charges were priced at when they were raised.
        // Cancelled ones are left out - they used to be billed for, because
        // this summed every order on the visit at today's catalogue price.
        var subTotal = lines.Where(l => !l.IsCancelled).Sum(l => l.ChargedAmount);
        var discount = Math.Max(req.DiscountAmount, 0);
        var total = subTotal - discount;

        // The lines the cashier ticked, in the order they ticked them. One
        // that is not on this visit is ignored rather than refused: the
        // payment itself is still good.
        var chosen = (req.Lines ?? new List<BillLineRequest>())
            .Select(l => lines.FirstOrDefault(x => x.Kind == l.Kind && x.Id == l.Id))
            .Where(x => x is not null)
            .Select(x => x!)
            .ToList();

        // What this payment is against. When the cashier ticked lines, it is
        // what those lines come to and nothing else: handing over 1,000 for a
        // 600 consultation gets 400 back, rather than quietly settling a test
        // nobody said they were paying for. A payment that names no lines is
        // against the whole visit, which is what every caller did before the
        // counter could choose.
        var owed = chosen.Count > 0
            ? chosen.Sum(PaymentAllocator.BalanceOf) - discount
            : total - visit.AmountPaid;

        var bill = new Bill
        {
            BillNumber = $"BL-{DateTime.Now:yyyyMMdd}-{(count + 1):D4}",
            VisitId = req.VisitId,
            SubTotal = subTotal,
            Discount = discount,
            Total = total,
            AmountPaid = req.AmountPaid,
            // Change is only handed back when the payment covers what it was
            // taken for; an instalment short of that gives none.
            Change = VisitCharges.ChangeFor(owed, req.AmountPaid),
            PaymentMethod = req.PaymentMethod,
            CreatedAt = DateTime.UtcNow,
            TakenByUserId = User.Id(),
            TakenBy = User.DisplayName()
        };

        // A discount settles value without money changing hands, so it is put
        // against the lines exactly as a payment is - otherwise a discounted
        // test would read as unpaid and stay behind the release gate. What
        // separates the two is the bill: Discount is not takings, and the
        // revenue summary counts only AmountPaid less Change.
        var settled = (req.AmountPaid - bill.Change) + discount;

        // A directed payment stops at the lines it was taken for; the rest of
        // the visit is not swept up behind it. An undirected one still falls
        // through the whole visit, oldest charge first.
        var fallback = chosen.Count > 0 ? Array.Empty<IChargeLine>() : (IEnumerable<IChargeLine>)lines;

        visit.UnallocatedCredit += PaymentAllocator.Apply(settled, chosen, fallback);
        visit.PaymentMethod = req.PaymentMethod;

        // The visit is restated from its lines, which now hold the payment.
        PaymentAllocator.Rollup(visit, lines);

        // Where the visit stands now this payment is in, not where this one
        // payment stands against the whole visit. The last instalment of three
        // settles the visit, and used to be filed as "Partial" all the same.
        bill.Status = visit.PaymentStatus;

        // Which charges this payment actually reached. Without this a bill is
        // a lump sum against a visit and nothing on it can say whether it has
        // been paid for.
        bill.Items = PaymentAllocator.LinesFor(lines, paidBefore);

        _db.Bills.Add(bill);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = bill.Id }, bill);
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var fromDate = from ?? DateTime.UtcNow.AddDays(-30);
        var toDate = to ?? DateTime.UtcNow;

        // Every bill in the window, settled or not. Filtering to Status "Paid"
        // left every part-payment out of the takings while the test it was
        // for still counted as performed.
        var bills = await _db.Bills
            .Where(b => b.CreatedAt >= fromDate && b.CreatedAt <= toDate)
            .ToListAsync();

        // Change handed back is not takings.
        var collected = bills.Sum(b => b.AmountPaid - b.Change);

        // What was billed is a property of the visit, not of each receipt
        // written against it. Summing every bill's Total counted a visit paid
        // in three instalments three times over, and then reported the two
        // phantom copies as money still owed.
        var visitIds = bills.Select(b => b.VisitId).Distinct().ToList();
        var visits = await _db.Visits
            .Where(v => visitIds.Contains(v.Id))
            .Select(v => new { v.TotalAmount, v.AmountPaid })
            .ToListAsync();

        var billed = visits.Sum(v => v.TotalAmount);
        var outstanding = visits.Sum(v => Math.Max(v.TotalAmount - v.AmountPaid, 0));

        return Ok(new
        {
            totalRevenue = collected,
            totalBilled = billed,
            outstanding,
            totalBills = bills.Count,
            visitsBilled = visits.Count,
            unsettledVisits = visits.Count(v => v.AmountPaid < v.TotalAmount),
            averageBill = visits.Count > 0 ? billed / visits.Count : 0,
            byMethod = bills
                .GroupBy(b => b.PaymentMethod)
                .Select(g => new
                {
                    method = g.Key,
                    amount = g.Sum(b => b.AmountPaid - b.Change),
                    count = g.Count()
                })
        });
    }
}

/// <summary>One charge a payment is being put against. See <see cref="ChargeKinds"/>.</summary>
public record BillLineRequest(string Kind, int Id);

public record CreateBillRequest(
    int VisitId,
    decimal DiscountAmount,
    decimal AmountPaid,
    string PaymentMethod,
    string? Notes,
    // Which charges the payment settles, in the order the cashier picked
    // them. Left out, the payment goes against the whole visit oldest first,
    // which is what every caller did before the cashier could choose.
    List<BillLineRequest>? Lines = null);
