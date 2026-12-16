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
    public async Task Booking_alone_raises_nothing()
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var appointment = Booking(patient, "Ultrasound");

        var order = await Ordering().EnsureOrderAsync(appointment);

        // A booking is an intention about a future day. Billing for a scan
        // nobody has had yet would start the clock on money not owed.
        Assert.Null(order);
        Assert.Empty(_clinic.Db.LabOrders);
    }

    [Theory]
    [InlineData("Scheduled")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    [InlineData("NoShow")]
    public async Task Nothing_is_raised_until_the_patient_is_here(string status)
    {
        SeedCatalogue();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var order = await Ordering().EnsureOrderAsync(Booking(patient, "Ultrasound", status));

        Assert.Null(order);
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
}
