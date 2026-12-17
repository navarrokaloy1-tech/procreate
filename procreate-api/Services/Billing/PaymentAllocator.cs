using ProCreateApi.Models;

namespace ProCreateApi.Services.Billing;

/// <summary>
/// Decides which service a peso belongs to.
///
/// A bill used to record a lump sum against a visit and nothing else, so the
/// only question the system could answer was "is this visit settled?". That is
/// not the question anyone asks at the counter. They ask whether the CBC in
/// front of them has been paid for, and on a visit carrying four charges and
/// one part-payment there was no answer: the gate either held every result
/// back or let them all go.
///
/// So each charge carries what has been collected against it, and that figure
/// is the record. It used to be re-derived from <see cref="Visit.AmountPaid"/>
/// on every recompute, oldest charge first, which could not drift but also
/// could not be directed: the cashier had no way to say "this payment is for
/// the ultrasound, not the consultation". Now the cashier says which lines a
/// payment settles and the line keeps it, with the visit's own total rolled up
/// from its lines rather than the other way round. There is still one account
/// of what was collected - it just lives a level down.
///
/// Money on a visit that no live charge is carrying becomes
/// <see cref="Visit.UnallocatedCredit"/>: paid in advance, or freed when a
/// charge that had been paid for was cancelled. It is spent on the next charge
/// added before any new money is asked for, so a cancellation never quietly
/// becomes a second charge.
/// </summary>
public static class PaymentAllocator
{
    /// <summary>
    /// Every live charge on a visit, oldest first. Ties between a test and a
    /// service sharing an id are broken by putting the test first, so the
    /// order is the same every time it is worked out.
    ///
    /// A charge being added right now has no id yet - EF assigns one on save,
    /// and this runs before that. Sorting on the raw id would put the unsaved
    /// line, at 0, ahead of everything already on the visit, and it would take
    /// credit that belonged to an older charge.
    /// </summary>
    public static IEnumerable<IChargeLine> InSpendingOrder(IEnumerable<IChargeLine> lines) =>
        lines
            .Where(l => l.IsBillable)
            .OrderBy(l => l.Id <= 0 ? int.MaxValue : l.Id)
            .ThenBy(l => l.Kind == ChargeKinds.Test ? 0 : 1);

    /// <summary>Whether this one charge has been paid for in full.</summary>
    public static bool IsPaidFor(IChargeLine line) => line.AmountPaid >= line.ChargedAmount;

    /// <summary>What this one charge still owes; never negative.</summary>
    public static decimal BalanceOf(IChargeLine line) =>
        Math.Max(line.ChargedAmount - line.AmountPaid, 0);

    /// <summary>
    /// Puts a payment against the lines it was taken for, in the order the
    /// cashier picked them, and parks whatever is left as credit.
    ///
    /// A line is never paid beyond its balance: tendering 1,000 for a 600
    /// consultation settles the consultation and the other 400 goes on to the
    /// next line the cashier picked, or to credit. That is what stops an
    /// overpayment on one line from making it look as though more work had
    /// been bought than was.
    /// </summary>
    /// <param name="chosen">
    /// The lines this payment is for, in the order they should be settled. An
    /// empty list means the payment was not directed at anything in
    /// particular, and it falls through to <paramref name="fallback"/>.
    /// </param>
    /// <param name="fallback">
    /// Where undirected money goes - every live line, oldest first. This is
    /// the old behaviour, kept for callers that take a lump sum against a
    /// whole visit.
    /// </param>
    /// <returns>What could not be put against any line, now sitting as credit.</returns>
    public static decimal Apply(
        decimal amount,
        IReadOnlyList<IChargeLine> chosen,
        IEnumerable<IChargeLine> fallback)
    {
        var pot = amount;

        foreach (var line in chosen.Concat(InSpendingOrder(fallback)).Distinct())
        {
            if (pot <= 0) break;

            // A cancelled line, or a study still only booked, takes nothing:
            // money must not land on work the clinic is not owed for.
            if (!line.IsBillable) continue;

            var share = Math.Min(pot, BalanceOf(line));
            line.AmountPaid += share;
            pot -= share;
        }

        return pot;
    }

    /// <summary>
    /// Spends a visit's credit on what it owes for, oldest charge first.
    ///
    /// Called whenever a charge is added: money already collected has to reach
    /// the new work before the patient is asked for more, or cancelling a test
    /// and ordering its replacement would charge for the same thing twice.
    /// </summary>
    public static void SpendCredit(Visit visit, IEnumerable<IChargeLine> lines)
    {
        if (visit.UnallocatedCredit <= 0) return;
        visit.UnallocatedCredit = Apply(visit.UnallocatedCredit, Array.Empty<IChargeLine>(), lines);
    }

    /// <summary>
    /// Takes a cancelled charge's money back off it and hands it to the visit
    /// as credit, where the next charge will pick it up. Without this, money
    /// collected for a test that was never performed would sit on the
    /// cancelled row, counted as neither spent nor available.
    /// </summary>
    public static void ReleaseToCredit(Visit visit, IChargeLine cancelled)
    {
        if (cancelled.AmountPaid <= 0) return;

        visit.UnallocatedCredit += cancelled.AmountPaid;
        cancelled.AmountPaid = 0;
    }

    /// <summary>
    /// Re-states the visit from its lines: what it is owed for, what has been
    /// collected, and where that leaves it.
    ///
    /// <paramref name="allLines"/> must be every charge on the visit. A short
    /// list would quietly write off the ones left out of it.
    /// </summary>
    public static void Rollup(Visit visit, IReadOnlyCollection<IChargeLine> allLines)
    {
        // A cancelled line holds no money and is owed nothing.
        foreach (var line in allLines.Where(l => l.IsCancelled))
            ReleaseToCredit(visit, line);

        // Only what the clinic is actually owed for. A booking the patient
        // has not come in for is on the board but not on the bill.
        var live = allLines.Where(l => l.IsBillable).ToList();

        visit.TotalAmount = live.Sum(l => l.ChargedAmount);
        visit.AmountPaid = live.Sum(l => l.AmountPaid) + visit.UnallocatedCredit;
        visit.PaymentStatus = VisitCharges.StatusFor(visit.TotalAmount, visit.AmountPaid);
    }

    /// <summary>
    /// The lines for a receipt: what each charge's paid figure grew by when
    /// this payment landed. Charges the payment did not reach are left out, so
    /// a receipt lists what was actually bought rather than everything on the
    /// visit.
    /// </summary>
    public static List<BillItem> LinesFor(
        IReadOnlyCollection<IChargeLine> allLines,
        IReadOnlyDictionary<(string Kind, int Id), decimal> paidBefore)
    {
        var lines = new List<BillItem>();

        foreach (var line in InSpendingOrder(allLines))
        {
            var before = paidBefore.TryGetValue((line.Kind, line.Id), out var p) ? p : 0;
            var delta = line.AmountPaid - before;
            if (delta <= 0) continue;

            lines.Add(new BillItem
            {
                LabOrderId = line is LabOrder order ? order.Id : null,
                VisitChargeId = line is VisitCharge charge ? charge.Id : null,
                Description = line.LineDescription,
                Amount = line.ChargedAmount,
                AmountPaid = delta
            });
        }

        return lines;
    }

    /// <summary>
    /// What each charge had been paid before a payment is applied, for working
    /// out the receipt lines afterwards. Keyed by kind as well as id, because
    /// a test and a service can share one.
    /// </summary>
    public static Dictionary<(string Kind, int Id), decimal> Snapshot(
        IEnumerable<IChargeLine> lines) =>
        lines.ToDictionary(l => (l.Kind, l.Id), l => l.AmountPaid);
}
