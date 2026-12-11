using ProCreateApi.Models;

namespace ProCreateApi.Services.Billing;

/// <summary>
/// What a consultation is owed for, and whether it has been settled.
///
/// The arithmetic was spread across four places that each added up
/// <see cref="LabTest.Price"/> at a different moment — registering a visit,
/// adding a test to one, taking one off, and raising the bill — so a visit's
/// total could disagree with its own bill, and a cancelled test went on being
/// charged for. It is answered here instead, from the charge each order
/// carries, so there is one number and one rule behind it.
/// </summary>
public static class VisitCharges
{
    /// <summary>A cancelled test is not chargeable. Nothing else excuses one.</summary>
    public static bool IsChargeable(LabOrder order) =>
        order.CancelledAt is null &&
        !string.Equals(order.Status, "Cancelled", StringComparison.OrdinalIgnoreCase);

    /// <summary>The sum of what the visit's live tests were charged at.</summary>
    public static decimal ChargeableTotal(IEnumerable<LabOrder> orders) =>
        orders.Where(IsChargeable).Sum(o => o.ChargedAmount);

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
    /// Re-derives the visit's total and payment standing from the orders given,
    /// which must be all of the visit's orders — a partial list would quietly
    /// write off the tests left out of it.
    /// </summary>
    public static void Recompute(Visit visit, IReadOnlyCollection<LabOrder> allOrders)
    {
        visit.TotalAmount = ChargeableTotal(allOrders);
        visit.PaymentStatus = StatusFor(visit.TotalAmount, visit.AmountPaid);

        // The split follows the total. Cancelling a test that had been paid
        // for has to hand its share to the tests still standing, or the visit
        // would read as settled while a test on it still read as unpaid.
        PaymentAllocator.Reallocate(visit, allOrders);
    }
}
