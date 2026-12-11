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
            .Include(b => b.Items)
            .FirstOrDefaultAsync(b => b.Id == id);
        return bill is null ? NotFound() : Ok(bill);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBillRequest req)
    {
        var visit = await _db.Visits.Include(v => v.LabOrders).ThenInclude(o => o.LabTest).FirstOrDefaultAsync(v => v.Id == req.VisitId);
        if (visit is null) return NotFound("Visit not found");

        // What each test had been paid before this payment, so the receipt can
        // say what this one bought rather than what the visit has bought.
        var paidBefore = PaymentAllocator.Snapshot(visit.LabOrders);

        var count = await _db.Bills.CountAsync();

        // What the visit's live tests were charged at when they were ordered.
        // Cancelled ones are left out — they used to be billed for, because
        // this summed every order on the visit at today's catalogue price.
        var subTotal = VisitCharges.ChargeableTotal(visit.LabOrders);
        var discount = req.DiscountAmount;
        var total = subTotal - discount;

        var bill = new Bill
        {
            BillNumber = $"BL-{DateTime.Now:yyyyMMdd}-{(count + 1):D4}",
            VisitId = req.VisitId,
            SubTotal = subTotal,
            Discount = discount,
            Total = total,
            AmountPaid = req.AmountPaid,
            // Change is only handed back when the payment covers what is left;
            // an instalment short of the balance gives none.
            Change = VisitCharges.ChangeFor(total - visit.AmountPaid, req.AmountPaid),
            PaymentMethod = req.PaymentMethod,
            CreatedAt = DateTime.UtcNow,
            TakenByUserId = User.Id(),
            TakenBy = User.DisplayName()
        };

        // Added to, not replaced. A second bill against the same visit used to
        // overwrite this, so the first payment vanished from the visit even
        // though its own bill still recorded it.
        visit.AmountPaid += req.AmountPaid - bill.Change;
        visit.PaymentMethod = req.PaymentMethod;
        visit.TotalAmount = total;
        visit.PaymentStatus = VisitCharges.StatusFor(visit.TotalAmount, visit.AmountPaid);

        // Where the visit stands now this payment is in, not where this one
        // payment stands against the whole visit. The last instalment of three
        // settles the visit, and used to be filed as "Partial" all the same.
        bill.Status = visit.PaymentStatus;

        // Spread what the visit now holds over its tests, then record which
        // ones this payment reached. Without this a bill is a lump sum against
        // a visit and no test on it can say whether it has been paid for.
        PaymentAllocator.Reallocate(visit, visit.LabOrders);
        bill.Items = PaymentAllocator.LinesFor(visit.LabOrders, paidBefore);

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

public record CreateBillRequest(int VisitId, decimal DiscountAmount, decimal AmountPaid, string PaymentMethod, string? Notes);
