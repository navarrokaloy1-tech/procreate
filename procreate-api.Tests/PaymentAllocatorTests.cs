using ProCreateApi.Models;
using ProCreateApi.Services.Billing;

namespace ProCreateApi.Tests;

/// <summary>
/// How a visit's money is spread across its tests. This is what the release
/// gate reads, so a wrong split here is not a reporting problem: it decides
/// which results a patient gets handed.
/// </summary>
public class PaymentAllocatorTests
{
    private static LabOrder Order(int id, decimal charged, string status = "Ordered") =>
        new() { Id = id, ChargedAmount = charged, Status = status };

    private static Visit VisitPaying(decimal paid) =>
        new() { Id = 1, AmountPaid = paid };

    [Fact]
    public void Money_clears_the_oldest_tests_first()
    {
        var visit = VisitPaying(250);
        var orders = new[] { Order(1, 150), Order(2, 150) };

        PaymentAllocator.Reallocate(visit, orders);

        Assert.Equal(150, orders[0].AmountPaid);
        Assert.Equal(100, orders[1].AmountPaid);
        Assert.Equal(0, visit.UnallocatedCredit);
    }

    [Fact]
    public void What_is_left_over_is_parked_as_credit()
    {
        var visit = VisitPaying(500);
        var orders = new[] { Order(1, 150) };

        PaymentAllocator.Reallocate(visit, orders);

        Assert.Equal(150, orders[0].AmountPaid);
        Assert.Equal(350, visit.UnallocatedCredit);
    }

    [Fact]
    public void A_cancelled_test_carries_nothing_and_its_money_moves_on()
    {
        var visit = VisitPaying(300);
        var cancelled = Order(1, 200, "Cancelled");
        cancelled.CancelledAt = DateTime.UtcNow;
        var live = Order(2, 200);

        PaymentAllocator.Reallocate(visit, new[] { cancelled, live });

        Assert.Equal(0, cancelled.AmountPaid);
        Assert.Equal(200, live.AmountPaid);
        Assert.Equal(100, visit.UnallocatedCredit);
    }

    [Fact]
    public void A_test_being_added_now_does_not_take_money_collected_before_it_existed()
    {
        // EF assigns the id on save, and the allocator runs before that, so a
        // test being added is sitting at id 0. Sorting on the raw id put it
        // ahead of everything already on the visit: it took the money, read as
        // paid for and released, while the test the patient had actually paid
        // for stayed behind the gate.
        var visit = VisitPaying(600);
        var existing = Order(6, 600);
        var justAdded = Order(0, 1500);

        PaymentAllocator.Reallocate(visit, new[] { existing, justAdded });

        Assert.Equal(600, existing.AmountPaid);
        Assert.Equal(0, justAdded.AmountPaid);
        Assert.True(PaymentAllocator.IsPaidFor(existing));
        Assert.False(PaymentAllocator.IsPaidFor(justAdded));
    }

    [Fact]
    public void Several_tests_added_together_keep_the_order_they_were_added_in()
    {
        var visit = VisitPaying(250);
        var first = Order(0, 150);
        var second = Order(0, 150);

        PaymentAllocator.Reallocate(visit, new[] { first, second });

        Assert.Equal(150, first.AmountPaid);
        Assert.Equal(100, second.AmountPaid);
    }

    [Fact]
    public void A_tests_balance_never_reads_negative()
    {
        var visit = VisitPaying(1000);
        var order = Order(1, 150);

        PaymentAllocator.Reallocate(visit, new[] { order });

        Assert.Equal(0, PaymentAllocator.BalanceOf(order));
    }
}
