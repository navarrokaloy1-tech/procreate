using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Billing;

namespace ProCreateApi.Tests;

/// <summary>
/// The counter: charging for a service, and settling the lines a patient is
/// actually paying for today.
///
/// A visit's total used to be the sum of its lab tests, so a consultation was
/// free of charge as far as the system was concerned, and a payment was a
/// lump sum against the whole visit with no way to say what it bought. Both
/// decide what the release gate lets out, so they are asserted here.
/// </summary>
public class CashierPaymentTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Cashier =
        TestClinic.Account(9, "cashier", Roles.Cashier);

    private sealed class Fixture : IDisposable
    {
        public TestClinic Clinic { get; } = new();
        public Patient Patient { get; }
        public Visit Visit { get; }

        public Fixture()
        {
            Patient = Clinic.AddPatient("Maria", "Santos");
            Visit = new Visit
            {
                PatientId = Patient.Id,
                VisitCode = "VS-TEST-0001",
                Status = "Registered"
            };
            Clinic.Db.Visits.Add(Visit);
            Clinic.Db.SaveChanges();
        }

        public Product AddService(string name, decimal price, string category = "Consultation")
        {
            var product = new Product
            {
                Name = name,
                Code = name[..Math.Min(4, name.Length)].ToUpperInvariant(),
                Category = category,
                Price = price
            };
            Clinic.Db.Products.Add(product);
            Clinic.Db.SaveChanges();
            return product;
        }

        /// <summary>A test on this visit, charged at the given price.</summary>
        public LabOrder AddTest(string name, decimal price)
        {
            var category = Clinic.Db.TestCategories.FirstOrDefault(c => c.Name == "Chemistry");
            if (category is null)
            {
                category = new TestCategory { Name = "Chemistry", Department = Departments.Laboratory };
                Clinic.Db.TestCategories.Add(category);
                Clinic.Db.SaveChanges();
            }

            var test = new LabTest { CategoryId = category.Id, Name = name, Code = name[..3].ToUpperInvariant(), Price = price };
            Clinic.Db.LabTests.Add(test);
            Clinic.Db.SaveChanges();

            var order = new LabOrder
            {
                VisitId = Visit.Id,
                LabTestId = test.Id,
                Status = "Ordered",
                ChargedAmount = price
            };
            Clinic.Db.LabOrders.Add(order);
            Clinic.Db.SaveChanges();
            return order;
        }

        public CashierController Counter() =>
            TestClinic.As(new CashierController(Clinic.Db, Clinic.Audit()), Cashier);

        public BillingController Billing() =>
            TestClinic.As(new BillingController(Clinic.Db), Cashier);

        /// <summary>The visit as the counter sees it, straight from the database.</summary>
        public Visit Reload() =>
            Clinic.Db.Visits
                .Include(v => v.LabOrders)
                .Include(v => v.Charges)
                .AsNoTracking()
                .First(v => v.Id == Visit.Id);

        public void Dispose() => Clinic.Dispose();
    }

    private static List<object> LinesOf(IActionResult result) =>
        Payload.Value<List<object>>(Payload.Body(result), "lines");

    private static object Line(IActionResult result, string description) =>
        LinesOf(result).First(l => Payload.Value<string>(l, "description") == description);

    // ------------------------------------------------------------------
    // Charging for something that is not a test
    // ------------------------------------------------------------------

    [Fact]
    public async Task A_consultation_can_be_charged_for()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);

        var result = await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        Assert.Equal(600m, Payload.Value<decimal>(Payload.Body(result), "total"));
        Assert.Equal("Unpaid", Payload.Value<string>(Payload.Body(result), "paymentStatus"));
        Assert.Equal(600m, Payload.Value<decimal>(Line(result, "Consultation Fee"), "charged"));
    }

    [Fact]
    public async Task A_visit_is_owed_for_its_services_and_its_tests_together()
    {
        using var f = new Fixture();
        f.AddTest("Creatinine", 350);
        var service = f.AddService("Consultation Fee", 600);

        var result = await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        Assert.Equal(950m, Payload.Value<decimal>(Payload.Body(result), "total"));
    }

    [Fact]
    public async Task A_charge_can_be_priced_over_the_catalogue()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);

        var result = await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, 800));

        Assert.Equal(800m, Payload.Value<decimal>(Line(result, "Consultation Fee"), "charged"));
    }

    [Fact]
    public async Task A_charge_keeps_its_price_when_the_service_is_repriced()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        service.Price = 900;
        f.Clinic.Db.SaveChanges();

        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();
        Assert.Equal(600m, charge.ChargedAmount);
        Assert.Equal("Consultation Fee", charge.Description);
    }

    [Fact]
    public async Task A_charge_for_a_service_that_is_not_on_the_list_is_refused()
    {
        using var f = new Fixture();

        var result = await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(4242, null, 500));

        Assert.Equal(400, Payload.StatusOf(result));
    }

    // ------------------------------------------------------------------
    // Settling the lines the patient is paying for
    // ------------------------------------------------------------------

    [Fact]
    public async Task A_payment_settles_only_the_lines_it_was_taken_for()
    {
        using var f = new Fixture();
        var creatinine = f.AddTest("Creatinine", 350);
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));

        var visit = f.Reload();

        Assert.Equal(600m, visit.Charges.Single().AmountPaid);
        Assert.Equal(0m, visit.LabOrders.Single(o => o.Id == creatinine.Id).AmountPaid);
        Assert.Equal("Partial", visit.PaymentStatus);
    }

    [Fact]
    public async Task A_patient_can_pay_for_the_scan_and_leave_the_consultation_owing()
    {
        using var f = new Fixture();
        var ultrasound = f.AddTest("Pelvic Ultrasound", 1300);
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 1300, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Test, ultrasound.Id) }));

        var visit = f.Reload();

        // The scan is paid for and may be released; the consultation is not.
        Assert.True(PaymentAllocator.IsPaidFor(visit.LabOrders.Single()));
        Assert.False(PaymentAllocator.IsPaidFor(visit.Charges.Single()));
    }

    [Fact]
    public async Task An_overpayment_on_one_line_does_not_pay_for_work_nobody_bought()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();
        var creatinine = f.AddTest("Creatinine", 350);

        // 1,000 handed over for a 600 consultation that was the only line
        // ticked. The extra does not quietly settle the test.
        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 1000, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));

        var visit = f.Reload();

        Assert.Equal(600m, visit.Charges.Single().AmountPaid);
        Assert.False(PaymentAllocator.IsPaidFor(visit.LabOrders.Single(o => o.Id == creatinine.Id)));
    }

    [Fact]
    public async Task A_receipt_names_what_the_payment_bought()
    {
        using var f = new Fixture();
        f.AddTest("Creatinine", 350);
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));

        var items = f.Clinic.Db.BillItems.AsNoTracking().ToList();

        Assert.Single(items);
        Assert.Equal("Consultation Fee", items[0].Description);
        Assert.Equal(charge.Id, items[0].VisitChargeId);
        Assert.Null(items[0].LabOrderId);
    }

    [Fact]
    public async Task A_visit_reads_as_paid_once_every_line_is_settled()
    {
        using var f = new Fixture();
        var creatinine = f.AddTest("Creatinine", 350);
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));
        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 350, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Test, creatinine.Id) }));

        var visit = f.Reload();

        Assert.Equal("Paid", visit.PaymentStatus);
        Assert.Equal(950m, visit.AmountPaid);
        Assert.Equal(0m, visit.UnallocatedCredit);
    }

    [Fact]
    public async Task A_payment_naming_nothing_still_clears_the_oldest_lines()
    {
        // Every caller before the cashier screen existed took a lump sum, and
        // those have to go on working.
        using var f = new Fixture();
        f.AddTest("Creatinine", 350);

        await f.Billing().Create(new CreateBillRequest(f.Visit.Id, 0, 350, "Cash", null));

        Assert.Equal("Paid", f.Reload().PaymentStatus);
    }

    // ------------------------------------------------------------------
    // Taking a charge off
    // ------------------------------------------------------------------

    [Fact]
    public async Task Taking_off_a_paid_charge_leaves_the_money_on_the_visit()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));

        await f.Counter().CancelCharge(charge.Id, new CancelChargeRequest("Charged in error"));

        var visit = f.Reload();

        Assert.Equal(0m, visit.TotalAmount);
        Assert.Equal(600m, visit.UnallocatedCredit);
        Assert.Equal(600m, visit.AmountPaid);
        Assert.Equal("Paid", visit.PaymentStatus);
    }

    [Fact]
    public async Task Money_freed_by_a_cancellation_pays_for_the_next_charge()
    {
        using var f = new Fixture();
        var consultation = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(consultation.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));
        await f.Counter().CancelCharge(charge.Id, null);

        var followUp = f.AddService("Follow-up Consultation", 400);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(followUp.Id, null, null));

        var visit = f.Reload();
        var live = visit.Charges.Single(c => c.CancelledAt is null);

        Assert.Equal(400m, live.AmountPaid);
        Assert.Equal(200m, visit.UnallocatedCredit);
    }

    [Fact]
    public async Task Taking_off_a_paid_charge_is_written_down()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 600, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Service, charge.Id) }));
        await f.Counter().CancelCharge(charge.Id, new CancelChargeRequest("Charged in error"));

        var entry = f.Clinic.Db.AuditLogs.AsNoTracking()
            .Single(a => a.EntityType == AuditEntities.VisitCharge);

        Assert.Equal(AuditActions.Overridden, entry.Action);
        Assert.Contains("Consultation Fee", entry.Details);
        Assert.Contains("Charged in error", entry.Details);
    }

    [Fact]
    public async Task A_charge_cannot_be_taken_off_twice()
    {
        using var f = new Fixture();
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));
        var charge = f.Clinic.Db.VisitCharges.AsNoTracking().First();

        await f.Counter().CancelCharge(charge.Id, null);
        var second = await f.Counter().CancelCharge(charge.Id, null);

        Assert.Equal(400, Payload.StatusOf(second));
    }

    // ------------------------------------------------------------------
    // What the counter is shown
    // ------------------------------------------------------------------

    [Fact]
    public async Task The_counter_sees_a_test_and_a_service_as_one_list()
    {
        using var f = new Fixture();
        f.AddTest("Creatinine", 350);
        var service = f.AddService("Consultation Fee", 600);
        await f.Counter().AddCharge(f.Visit.Id, new AddChargeRequest(service.Id, null, null));

        var lines = LinesOf(await f.Counter().GetVisit(f.Visit.Id));

        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => Payload.Value<string>(l, "kind") == ChargeKinds.Test);
        Assert.Contains(lines, l => Payload.Value<string>(l, "kind") == ChargeKinds.Service);
    }

    [Fact]
    public async Task A_settled_visit_is_out_of_the_way_by_default()
    {
        using var f = new Fixture();
        var creatinine = f.AddTest("Creatinine", 350);
        await f.Billing().Create(new CreateBillRequest(
            f.Visit.Id, 0, 350, "Cash", null,
            new List<BillLineRequest> { new(ChargeKinds.Test, creatinine.Id) }));

        var owing = await f.Counter().GetVisits(null, null, null);
        var everything = await f.Counter().GetVisits(null, "all", null);

        Assert.Equal(0, Payload.Value<int>(Payload.Body(owing), "total"));
        Assert.Equal(1, Payload.Value<int>(Payload.Body(everything), "total"));
    }
}
