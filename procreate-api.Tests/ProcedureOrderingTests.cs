using Microsoft.EntityFrameworkCore;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Appointments;

namespace ProCreateApi.Tests;

/// <summary>
/// A patient arriving for a booked procedure, and the diagnostic order it
/// raises.
///
/// The Procedures calendar and the Diagnostics console used to be strangers:
/// an ultrasound could be booked and performed and the imaging tab stayed
/// empty, so there was no order to read, nowhere to file the pictures and
/// nothing to print for the patient. These cover the join, and the cases where
/// it must do nothing.
/// </summary>
public class ProcedureOrderingTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    public void Dispose() => _clinic.Dispose();

    private ProcedureOrdering Ordering() => new(_clinic.Db);

    /// <summary>The catalogue as startup leaves it: services, then their tests.</summary>
    private void SeedCatalogue()
    {
        ProcedureCatalogue.Ensure(_clinic.Db);
        CatalogueReconciler.Reconcile(_clinic.Db);
    }

    private Appointment Booking(Patient patient, string service, string status = "Scheduled")
    {
        var doctor = _clinic.AddDoctor();
        var appointment = new Appointment
        {
            AppointmentCode = $"AP-{Guid.NewGuid().ToString()[..6]}",
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            Service = service,
            ScheduledAt = DateTime.UtcNow,
            Status = status
        };
        _clinic.Db.Appointments.Add(appointment);
        _clinic.Db.SaveChanges();
        return appointment;
    }

    // --- The catalogue --------------------------------------------------

    [Fact]
    public void Every_bookable_procedure_becomes_an_orderable_service()
    {
        SeedCatalogue();

        foreach (var name in ProcedureServices.Names)
        {
            Assert.True(_clinic.Db.Products.Any(p => p.Name == name), $"{name} has no service");
            Assert.True(_clinic.Db.LabTests.Any(t => t.Name == name && t.IsActive),
                $"{name} has no orderable test");
        }
    }

    [Fact]
    public void A_booked_ultrasound_lands_on_the_imaging_board()
    {
        SeedCatalogue();

        var test = _clinic.Db.LabTests.Include(t => t.Category).Single(t => t.Name == "Ultrasound");

        Assert.Equal(Departments.Imaging, test.Category.Department);
        // Imaging studies all take pictures, which is the point of the join:
        // the sonologist files the scan against the order.
        Assert.True(LabImaging.Allows(test.Category.Department, test.Name, test.Code));
    }

    [Fact]
    public void IUI_is_a_laboratory_study_that_files_images()
    {
        SeedCatalogue();

        var test = _clinic.Db.LabTests.Include(t => t.Category).Single(t => t.Name == "IUI");

        Assert.Equal(Departments.Laboratory, test.Category.Department);
        Assert.True(LabImaging.Allows(test.Category.Department, test.Name, test.Code));
    }

    [Fact]
    public void An_existing_service_keeps_its_own_price()
    {
        _clinic.Db.Products.Add(new Product
        {
            Code = "US-999", Name = "Ultrasound", Category = "Imaging", Price = 1850m
        });
        _clinic.Db.SaveChanges();

        ProcedureCatalogue.Ensure(_clinic.Db);

        // Service Management owns a service once it exists; the default price
        // is only ever used to create one that is missing.
        var service = _clinic.Db.Products.Single(p => p.Name == "Ultrasound");
        Assert.Equal(1850m, service.Price);
    }

    // --- Raising the order ----------------------------------------------

    [Fact]
    public async Task Arriving_for_a_procedure_raises_its_order()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound", "CheckedIn");

        var order = await Ordering().EnsureOrderAsync(appointment);
        await _clinic.Db.SaveChangesAsync();

        Assert.NotNull(order);
        var saved = _clinic.Db.LabOrders.Include(o => o.LabTest).Single();
        Assert.Equal("Ultrasound", saved.LabTest.Name);
        Assert.Equal("Ordered", saved.Status);
    }

    [Fact]
    public async Task The_order_is_charged_at_the_service_price()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound", "CheckedIn");

        var order = await Ordering().EnsureOrderAsync(appointment);
        await _clinic.Db.SaveChangesAsync();

        var price = _clinic.Db.Products.Single(p => p.Name == "Ultrasound").Price;
        Assert.Equal(price, order!.ChargedAmount);

        // And the visit is totalled from it, so the cashier has something to
        // collect and the release gate has something to read.
        var visit = _clinic.Db.Visits.Single(v => v.Id == order.VisitId);
        Assert.Equal(price, visit.TotalAmount);
        Assert.Equal("Unpaid", visit.PaymentStatus);
    }

    [Fact]
    public async Task Checking_in_twice_does_not_order_the_scan_twice()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound", "CheckedIn");

        var first = await Ordering().EnsureOrderAsync(appointment);
        await _clinic.Db.SaveChangesAsync();

        appointment.Status = "InProgress";
        var second = await Ordering().EnsureOrderAsync(appointment);
        await _clinic.Db.SaveChangesAsync();

        Assert.Equal(first!.Id, second!.Id);
        Assert.Single(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task Two_procedures_the_same_day_share_one_visit()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound", "CheckedIn"));
        await _clinic.Db.SaveChangesAsync();
        await Ordering().EnsureOrderAsync(Booking(patient, "Semen Analysis", "CheckedIn"));
        await _clinic.Db.SaveChangesAsync();

        // One visit, so the patient is billed once and settles once.
        var visit = Assert.Single(_clinic.Db.Visits);
        Assert.Equal(2, _clinic.Db.LabOrders.Count(o => o.VisitId == visit.Id));

        var expected = _clinic.Db.Products
            .Where(p => p.Name == "Ultrasound" || p.Name == "Semen Analysis")
            .Sum(p => p.Price);
        Assert.Equal(expected, visit.TotalAmount);
    }

    // --- When it must do nothing ----------------------------------------

    [Fact]
    public async Task Booking_alone_puts_the_study_on_the_board()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound");

        var order = await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        // The department sees what its day holds rather than finding out
        // when the patient walks in.
        Assert.NotNull(order);
        Assert.Equal(LabOrder.BookedStatus, order!.Status);
    }

    [Fact]
    public async Task A_booking_is_not_money_owed()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound"));
        _clinic.Db.SaveChanges();

        // On the board, off the bill. A scan nobody has had yet must not
        // reach the patient's balance.
        var visit = _clinic.Db.Visits.Single();
        Assert.Equal(0m, visit.TotalAmount);
        Assert.Equal("Paid", visit.PaymentStatus);
    }

    [Theory]
    [InlineData("Scheduled")]
    [InlineData("Confirmed")]
    [InlineData("Pending")]
    public async Task Every_booked_status_waits_on_the_board(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var order = await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound", status));

        Assert.NotNull(order);
        Assert.Equal(LabOrder.BookedStatus, order!.Status);
    }

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("NoShow")]
    public async Task A_booking_that_is_already_off_raises_nothing(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var order = await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound", status));

        Assert.Null(order);
        Assert.Empty(_clinic.Db.LabOrders);

        // And no empty visit left behind for it either.
        Assert.Empty(_clinic.Db.Visits);
    }

    [Fact]
    public async Task Arriving_turns_the_booking_into_money_owed()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound");

        await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        appointment.Status = "CheckedIn";
        var order = await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        Assert.Equal("Ordered", order!.Status);

        var price = _clinic.Db.LabTests.Single(t => t.Name == "Ultrasound").Price;
        var visit = _clinic.Db.Visits.Single();
        Assert.Equal(price, visit.TotalAmount);
        Assert.Equal("Unpaid", visit.PaymentStatus);

        // Still the one study: arriving promotes the booking rather than
        // ordering the scan a second time.
        Assert.Single(_clinic.Db.LabOrders);
    }

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("NoShow")]
    public async Task Calling_the_booking_off_takes_the_study_with_it(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound");

        await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        appointment.Status = status;
        var order = await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        // Otherwise the board fills up with scans that will never happen.
        Assert.Equal("Cancelled", order!.Status);
        Assert.NotNull(order.CancelledAt);
        Assert.Equal(0m, _clinic.Db.Visits.Single().TotalAmount);
    }

    [Fact]
    public async Task Work_already_under_way_is_not_cancelled_by_the_calendar()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound", "CheckedIn");

        var order = await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        order!.Status = "Resulted";
        _clinic.Db.SaveChanges();

        appointment.Status = "Cancelled";
        await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        // The scan was done and read. Tidying the calendar afterwards must
        // not write off work the clinic is owed for.
        Assert.Equal("Resulted", _clinic.Db.LabOrders.Single().Status);
    }

    [Fact]
    public async Task A_booked_study_keeps_the_price_it_was_quoted()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound");

        await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        var quoted = _clinic.Db.LabOrders.Single().ChargedAmount;

        // Service Management re-prices the scan between booking and arrival.
        var test = _clinic.Db.LabTests.Single(t => t.Name == "Ultrasound");
        test.Price = quoted + 500m;
        _clinic.Db.SaveChanges();

        appointment.Status = "CheckedIn";
        await Ordering().EnsureOrderAsync(appointment);
        _clinic.Db.SaveChanges();

        // The patient is asked for the price they were quoted.
        Assert.Equal(quoted, _clinic.Db.LabOrders.Single().ChargedAmount);
        Assert.Equal(quoted, _clinic.Db.Visits.Single().TotalAmount);
    }

    [Fact]
    public async Task A_consultation_raises_nothing()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var order = await Ordering()
            .EnsureOrderAsync(Booking(patient, "General Consultation", "CheckedIn"));

        Assert.Null(order);
        Assert.Empty(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task A_retired_service_does_not_block_the_check_in()
    {
        SeedCatalogue();
        foreach (var test in _clinic.Db.LabTests.Where(t => t.Name == "Ultrasound"))
            test.IsActive = false;
        _clinic.Db.SaveChanges();

        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        // Answers null rather than throwing: refusing the check-in over a
        // catalogue problem would strand a patient standing at the desk.
        var order = await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound", "CheckedIn"));

        Assert.Null(order);
    }

    // --- Catching up the ones that arrived too early --------------------

    [Fact]
    public async Task A_procedure_that_arrived_before_the_join_gets_its_order()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");

        // The appointment is already under way: nobody changed its status
        // through the controller, so nothing ever raised the study.
        Booking(patient, "Ultrasound", "InProgress");
        Assert.Empty(_clinic.Db.LabOrders);

        var raised = await Ordering().BackfillAsync();

        Assert.Equal(1, raised);
        var order = _clinic.Db.LabOrders.Include(o => o.LabTest).Single();
        Assert.Equal("Ultrasound", order.LabTest.Name);
        Assert.Equal("Ordered", order.Status);
    }

    [Theory]
    [InlineData("CheckedIn")]
    [InlineData("InProgress")]
    [InlineData("Completed")]
    public async Task Every_arrived_status_is_caught_up(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "Ultrasound", status);

        Assert.Equal(1, await Ordering().BackfillAsync());
    }

    [Theory]
    [InlineData("Scheduled")]
    [InlineData("Confirmed")]
    [InlineData("Pending")]
    public async Task A_booking_still_waiting_is_caught_up_as_booked(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "Ultrasound", status);

        Assert.Equal(1, await Ordering().BackfillAsync());

        var order = _clinic.Db.LabOrders.Single();
        Assert.Equal(LabOrder.BookedStatus, order.Status);
        Assert.Equal(0m, _clinic.Db.Visits.Single().TotalAmount);
    }

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("NoShow")]
    public async Task A_booking_that_came_to_nothing_is_left_alone(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "Ultrasound", status);

        Assert.Equal(0, await Ordering().BackfillAsync());
        Assert.Empty(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task Running_it_twice_raises_nothing_the_second_time()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "Ultrasound", "InProgress");

        Assert.Equal(1, await Ordering().BackfillAsync());

        // Every start runs this, so a second pass must be a no-op rather than
        // a second scan to pay for.
        Assert.Equal(0, await Ordering().BackfillAsync());
        Assert.Single(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task An_archived_booking_is_not_caught_up()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        var appointment = Booking(patient, "Ultrasound", "Completed");
        appointment.IsArchived = true;
        _clinic.Db.SaveChanges();

        // Taking a booking off the calendar is how this clinic says it did
        // not happen; catching it up would bill for it.
        Assert.Equal(0, await Ordering().BackfillAsync());
        Assert.Empty(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task Consultations_are_never_caught_up()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "General Consultation", "Completed");

        Assert.Equal(0, await Ordering().BackfillAsync());
        Assert.Empty(_clinic.Db.LabOrders);
    }

    [Fact]
    public async Task Two_scans_on_one_day_settle_on_a_single_visit()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");

        var day = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
        foreach (var service in new[] { "Ultrasound", "IUI" })
        {
            var appointment = Booking(patient, service, "Completed");
            appointment.ScheduledAt = day;
            _clinic.Db.SaveChanges();
        }

        Assert.Equal(2, await Ordering().BackfillAsync());

        // One visit for the morning, so the patient is billed once and
        // settles once rather than being handed two bills.
        Assert.Single(_clinic.Db.Visits);
        Assert.Equal(2, _clinic.Db.LabOrders.Count());
    }

    [Fact]
    public async Task The_caught_up_study_is_charged_at_the_catalogue_price()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Trae", "Young");
        Booking(patient, "Ultrasound", "Completed");

        await Ordering().BackfillAsync();

        var price = _clinic.Db.LabTests.Single(t => t.Name == "Ultrasound").Price;
        var order = _clinic.Db.LabOrders.Single();
        Assert.Equal(price, order.ChargedAmount);

        // And the visit knows what it is owed, so the cashier board shows it.
        var visit = _clinic.Db.Visits.Single();
        Assert.Equal(price, visit.TotalAmount);
    }
}
