using ProCreateApi.Models;
using ProCreateApi.Services.Billing;

namespace ProCreateApi.Tests;

/// <summary>
/// How a visit's money is spread across the things it was collected for.
/// This is what the release gate reads, so a wrong split here is not a
/// reporting problem: it decides which results a patient gets handed.
/// </summary>
public class PaymentAllocatorTests
{
    private static LabOrder Test(int id, decimal charged, string status = "Ordered") =>
        new() { Id = id, ChargedAmount = charged, Status = status };

    private static VisitCharge Service(int id, decimal charged, string description = "Consultation") =>
        new() { Id = id, ChargedAmount = charged, Description = description };

    private static Visit Visit() => new() { Id = 1 };

    private static void Settle(Visit visit, decimal amount, params IChargeLine[] chosen)
    {
        visit.UnallocatedCredit += PaymentAllocator.Apply(amount, chosen, Array.Empty<IChargeLine>());
    }

    // ------------------------------------------------------------------
    // A payment goes where the cashier sent it
    // ------------------------------------------------------------------

    [Fact]
    public void A_payment_settles_the_line_it_was_taken_for()
    {
        var consultation = Service(1, 600);
        var ultrasound = Test(1, 1500);

        Settle(Visit(), 600, consultation);

        Assert.True(PaymentAllocator.IsPaidFor(consultation));
        Assert.Equal(0, ultrasound.AmountPaid);
    }

    [Fact]
    public void A_payment_can_skip_an_older_line()
    {
        // The whole point of letting the cashier pick: the patient is paying
        // for the scan today and settling the consultation on the way out.
        var consultation = Service(1, 600);
        var ultrasound = Test(1, 1500);

        Settle(Visit(), 1500, ultrasound);

        Assert.True(PaymentAllocator.IsPaidFor(ultrasound));
        Assert.False(PaymentAllocator.IsPaidFor(consultation));
    }

    [Fact]
    public void A_line_is_never_paid_past_its_balance()
    {
        // Tendering 1,000 for a 600 consultation settles it; the rest goes on
        // to the next line picked, not onto the consultation.
        var consultation = Service(1, 600);
        var ultrasound = Test(1, 1500);

        Settle(Visit(), 1000, consultation, ultrasound);

        Assert.Equal(600, consultation.AmountPaid);
        Assert.Equal(400, ultrasound.AmountPaid);
    }

    [Fact]
    public void What_no_line_can_take_becomes_credit()
    {
        var visit = Visit();
        var consultation = Service(1, 600);

        Settle(visit, 1000, consultation);

        Assert.Equal(600, consultation.AmountPaid);
        Assert.Equal(400, visit.UnallocatedCredit);
    }

    [Fact]
    public void An_undirected_payment_clears_the_oldest_lines_first()
    {
        var visit = Visit();
        var first = Test(1, 150);
        var second = Test(2, 150);

        visit.UnallocatedCredit += PaymentAllocator.Apply(
            250, Array.Empty<IChargeLine>(), new IChargeLine[] { second, first });

        Assert.Equal(150, first.AmountPaid);
        Assert.Equal(100, second.AmountPaid);
    }

    // ------------------------------------------------------------------
    // Spending order
    // ------------------------------------------------------------------

    [Fact]
    public void A_line_being_added_now_does_not_take_money_collected_before_it_existed()
    {
        // EF assigns the id on save, and the allocator runs before that, so a
        // charge being added is sitting at id 0. Sorting on the raw id put it
        // ahead of everything already on the visit: it took the money, read
        // as paid for and released, while the test the patient had actually
        // paid for stayed behind the gate.
        var visit = Visit();
        var existing = Test(6, 600);
        var justAdded = Test(0, 1500);

        visit.UnallocatedCredit = 600;
        PaymentAllocator.SpendCredit(visit, new IChargeLine[] { existing, justAdded });

        Assert.Equal(600, existing.AmountPaid);
        Assert.Equal(0, justAdded.AmountPaid);
    }

    [Fact]
    public void A_test_and_a_service_sharing_an_id_keep_a_settled_order()
    {
        var visit = Visit();
        var test = Test(1, 100);
        var service = Service(1, 100);

        visit.UnallocatedCredit = 100;
        PaymentAllocator.SpendCredit(visit, new IChargeLine[] { service, test });

        Assert.Equal(100, test.AmountPaid);
        Assert.Equal(0, service.AmountPaid);
    }

    // ------------------------------------------------------------------
    // Credit, cancellation and the rollup
    // ------------------------------------------------------------------

    [Fact]
    public void Credit_is_spent_on_the_next_charge_before_more_money_is_asked_for()
    {
        var visit = Visit();
        visit.UnallocatedCredit = 250;
        var added = Test(5, 150);

        PaymentAllocator.SpendCredit(visit, new IChargeLine[] { added });

        Assert.Equal(150, added.AmountPaid);
        Assert.Equal(100, visit.UnallocatedCredit);
    }

    [Fact]
    public void A_cancelled_charge_hands_its_money_back_to_the_visit()
    {
        var visit = Visit();
        var cancelled = Service(1, 200);
        cancelled.AmountPaid = 200;
        cancelled.CancelledAt = DateTime.UtcNow;

        PaymentAllocator.Rollup(visit, new IChargeLine[] { cancelled });

        Assert.Equal(0, cancelled.AmountPaid);
        Assert.Equal(200, visit.UnallocatedCredit);
        Assert.Equal(0, visit.TotalAmount);
        Assert.Equal(200, visit.AmountPaid);
    }

    [Fact]
    public void A_visit_is_owed_for_its_tests_and_its_services_together()
    {
        var visit = Visit();
        var consultation = Service(1, 600);
        var cbc = Test(1, 350);

        PaymentAllocator.Rollup(visit, new IChargeLine[] { consultation, cbc });

        Assert.Equal(950, visit.TotalAmount);
        Assert.Equal("Unpaid", visit.PaymentStatus);
    }

    [Fact]
    public void A_visit_reads_as_partial_until_every_line_is_settled()
    {
        var visit = Visit();
        var consultation = Service(1, 600);
        var cbc = Test(1, 350);

        Settle(visit, 600, consultation);
        PaymentAllocator.Rollup(visit, new IChargeLine[] { consultation, cbc });

        Assert.Equal("Partial", visit.PaymentStatus);
        Assert.Equal(600, visit.AmountPaid);
        Assert.Equal(350, VisitCharges.Balance(visit));

        Settle(visit, 350, cbc);
        PaymentAllocator.Rollup(visit, new IChargeLine[] { consultation, cbc });

        Assert.Equal("Paid", visit.PaymentStatus);
        Assert.True(VisitCharges.IsSettled(visit));
    }

    [Fact]
    public void A_balance_never_reads_negative()
    {
        var consultation = Service(1, 150);
        Settle(Visit(), 1000, consultation);

        Assert.Equal(0, PaymentAllocator.BalanceOf(consultation));
    }

    // ------------------------------------------------------------------
    // The receipt
    // ------------------------------------------------------------------

    [Fact]
    public void A_receipt_lists_only_what_this_payment_bought()
    {
        var visit = Visit();
        var consultation = Service(1, 600);
        var cbc = Test(1, 350);
        var lines = new IChargeLine[] { consultation, cbc };

        // Already settled before this payment.
        Settle(visit, 600, consultation);

        var before = PaymentAllocator.Snapshot(lines);
        Settle(visit, 350, cbc);

        var items = PaymentAllocator.LinesFor(lines, before);

        Assert.Single(items);
        Assert.Equal(cbc.Id, items[0].LabOrderId);
        Assert.Null(items[0].VisitChargeId);
        Assert.Equal(350, items[0].AmountPaid);
    }

    [Fact]
    public void A_receipt_line_for_a_service_names_the_service()
    {
        var visit = Visit();
        var consultation = Service(1, 600, "Consultation Fee");
        var lines = new IChargeLine[] { consultation };

        var before = PaymentAllocator.Snapshot(lines);
        Settle(visit, 600, consultation);

        var items = PaymentAllocator.LinesFor(lines, before);

        Assert.Single(items);
        Assert.Null(items[0].LabOrderId);
        Assert.Equal(consultation.Id, items[0].VisitChargeId);
        Assert.Equal("Consultation Fee", items[0].Description);
    }
}
