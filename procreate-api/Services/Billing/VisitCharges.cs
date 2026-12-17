using ProCreateApi.Models;

namespace ProCreateApi.Services.Billing;

/// <summary>
/// What a consultation is owed for, and whether it has been settled.
///
/// The arithmetic was spread across four places that each added up
/// <see cref="LabTest.Price"/> at a different moment — registering a visit,
/// adding a test to one, taking one off, and raising the bill — so a visit's
/// total could disagree with its own bill, and a cancelled test went on being
/// charged for. It is answered here instead, from the charge each line
/// carries, so there is one number and one rule behind it.
/// </summary>
public static class VisitCharges
{
    /// <summary>
    /// A cancelled test is not chargeable, and neither is one the patient has
    /// only booked - that study has not happened yet.
    /// </summary>
    public static bool IsChargeable(LabOrder order) => ((IChargeLine)order).IsBillable;

    /// <summary>A cancelled service is not chargeable either.</summary>
    public static bool IsChargeable(VisitCharge charge) => ((IChargeLine)charge).IsBillable;

    /// <summary>The sum of what the visit's live tests were charged at.</summary>
    public static decimal ChargeableTotal(IEnumerable<LabOrder> orders) =>
        orders.Where(IsChargeable).Sum(o => o.ChargedAmount);

    /// <summary>
    /// Every charge on a visit, tests and services together, as the money
    /// machinery sees them. This is the list the allocator and the totals
    /// want: a visit owes for what it was given, and which console happened
    /// to raise a line is not the cashier's concern.
    /// </summary>
    public static List<IChargeLine> AllLines(Visit visit) =>
        visit.LabOrders.Cast<IChargeLine>().Concat(visit.Charges).ToList();

    /// <summary>
    /// What to hand back for a payment against an outstanding balance.
    /// Only the excess over what is still owed is change; a payment short of
    /// the balance is an instalment and gives none. Returning the raw
    /// difference would make every instalment look like a negative change and
    /// quietly understate the takings.
    /// </summary>
    public static decimal ChangeFor(decimal owed, decimal tendered) =>
        tendered > owed ? tendered - owed : 0;

    /// <summary>
    /// Paid | Partial | Unpaid. A visit with nothing to pay for reads as paid,
    /// which is what lets a no-charge consultation release normally.
    /// </summary>
    public static string StatusFor(decimal total, decimal paid) =>
        paid >= total ? "Paid" : paid > 0 ? "Partial" : "Unpaid";

    /// <summary>What is still owed; zero or less means nothing is.</summary>
    public static decimal Balance(Visit visit) => visit.TotalAmount - visit.AmountPaid;

    /// <summary>Whether the visit has been paid for in full.</summary>
    public static bool IsSettled(Visit visit) => Balance(visit) <= 0;

    /// <summary>
    /// Re-derives the visit's total and payment standing from the lines given,
    /// which must be all of the visit's charges — a partial list would quietly
    /// write off the ones left out of it.
    ///
    /// Credit is spent first: money already collected has to reach a newly
    /// added charge before the patient is asked for more.
    /// </summary>
    public static void Recompute(Visit visit, IReadOnlyCollection<IChargeLine> allLines)
    {
        // A cancelled line hands its money back before anything else looks at
        // the totals, so the freed money is available to the live lines below.
        foreach (var line in allLines.Where(l => l.IsCancelled))
            PaymentAllocator.ReleaseToCredit(visit, line);

        PaymentAllocator.SpendCredit(visit, allLines);
        PaymentAllocator.Rollup(visit, allLines);
    }

    /// <summary>
    /// The same for the ordering paths, which build the order list by hand to
    /// keep EF's relationship fixup from counting a new order twice.
    ///
    /// The visit's <see cref="Visit.Charges"/> must be loaded. They are read
    /// straight off the visit here, so a query that left them out would roll
    /// the visit up as though its consultation fee had been written off.
    /// </summary>
    public static void RecomputeOrders(Visit visit, IReadOnlyCollection<LabOrder> allOrders) =>
        Recompute(visit, allOrders.Cast<IChargeLine>().Concat(visit.Charges).ToList());
}
