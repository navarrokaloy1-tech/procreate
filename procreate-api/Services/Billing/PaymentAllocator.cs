using ProCreateApi.Models;

namespace ProCreateApi.Services.Billing;

/// <summary>
/// Decides which test a peso belongs to.
///
/// A bill used to record a lump sum against a visit and nothing else, so the
/// only question the system could answer was "is this visit settled?". That is
/// not the question anyone asks at the counter. They ask whether the CBC in
/// front of them has been paid for, and on a visit carrying four tests and one
/// part-payment there was no answer: the gate either held every result back or
/// let them all go.
///
/// So the money is spread over the visit's live tests, oldest first, and each
/// order carries its own share. Nothing here is a second record of what was
/// collected — <see cref="Visit.AmountPaid"/> remains the only account of that,
/// and every share is re-derived from it. That is deliberate. A stored split
/// kept alongside the total is a second truth, and the two drift the first time
/// a test is cancelled; re-deriving cannot drift, and it also means a
/// cancelled test's money moves to the tests still standing by itself rather
/// than needing a refund path nobody would remember to call.
/// </summary>
public static class PaymentAllocator
{
    /// <summary>
    /// The order money is spent in. Oldest first, so the tests a patient has
    /// been waiting on longest clear first, and so the same visit always
    /// splits the same way however often this runs.
    ///
    /// A test being added right now has no id yet - EF assigns one on save,
    /// and the allocator runs before that. Sorting on the raw id would put the
    /// unsaved order, at 0, ahead of every test already on the visit, and it
    /// would take its share of money collected before it existed: the new test
    /// would read as paid for and release, while the test the patient actually
    /// paid for stayed behind the gate. So an order with no id sorts last,
    /// which is where it belongs - it is the newest thing on the visit. The
    /// sort is stable, so several added together keep the order they were
    /// added in.
    /// </summary>
    private static IEnumerable<LabOrder> InSpendingOrder(IEnumerable<LabOrder> orders) =>
        orders.Where(VisitCharges.IsChargeable).OrderBy(o => o.Id <= 0 ? int.MaxValue : o.Id);

    /// <summary>
    /// Spreads what the visit has collected across its live tests and parks
    /// whatever is left over as credit.
    ///
    /// <paramref name="allOrders"/> must be every order on the visit. A short
    /// list would hand the tests left out of it a share of nothing and then
    /// report their money as unallocated credit.
    /// </summary>
    public static void Reallocate(Visit visit, IReadOnlyCollection<LabOrder> allOrders)
    {
        var pot = visit.AmountPaid;

        foreach (var order in InSpendingOrder(allOrders))
        {
            var share = Math.Min(pot, order.ChargedAmount);
            order.AmountPaid = share;
            pot -= share;
        }

        // A cancelled test holds nothing. Its money is not lost - it falls
        // through to the tests still standing, or to credit below.
        foreach (var order in allOrders.Where(o => !VisitCharges.IsChargeable(o)))
            order.AmountPaid = 0;

        visit.UnallocatedCredit = pot;
    }

    /// <summary>Whether this one test has been paid for in full.</summary>
    public static bool IsPaidFor(LabOrder order) =>
        order.AmountPaid >= order.ChargedAmount;

    /// <summary>What this one test still owes; never negative.</summary>
    public static decimal BalanceOf(LabOrder order) =>
        Math.Max(order.ChargedAmount - order.AmountPaid, 0);

    /// <summary>
    /// The lines for a receipt: what each test's share grew by when this
    /// payment landed. Tests the payment did not reach are left out, so a
    /// receipt lists what was actually bought rather than every test on the
    /// visit.
    /// </summary>
    public static List<BillItem> LinesFor(
        IReadOnlyCollection<LabOrder> allOrders,
        IReadOnlyDictionary<int, decimal> paidBefore)
    {
        var lines = new List<BillItem>();

        foreach (var order in InSpendingOrder(allOrders))
        {
            var before = paidBefore.TryGetValue(order.Id, out var p) ? p : 0;
            var delta = order.AmountPaid - before;
            if (delta <= 0) continue;

            lines.Add(new BillItem
            {
                LabOrderId = order.Id,
                Description = order.LabTest?.Name ?? string.Empty,
                Amount = order.ChargedAmount,
                AmountPaid = delta
            });
        }

        return lines;
    }

    /// <summary>
    /// What each order had been paid before a payment is applied, for working
    /// out the receipt lines afterwards.
    /// </summary>
    public static Dictionary<int, decimal> Snapshot(IEnumerable<LabOrder> orders) =>
        orders.ToDictionary(o => o.Id, o => o.AmountPaid);
}
