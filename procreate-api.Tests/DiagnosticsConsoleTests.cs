using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Billing;
using ProCreateApi.Services.Inventory;
using ProCreateApi.Services.Lab;

namespace ProCreateApi.Tests;

/// <summary>
/// What the Diagnostics console is served: how patients are named and
/// ordered, which stage tabs each department offers, and what saving a
/// reading does to an order.
/// </summary>
public class DiagnosticsConsoleTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    public void Dispose() => _clinic.Dispose();

    private LabController Console(string role = "Staff") =>
        TestClinic.As(
            new LabController(_clinic.Db, new InventoryLedger(_clinic.Db), _clinic.Audit()),
            TestClinic.Account(4, "medtech", role));

    private static List<object> Rows(IActionResult result) =>
        ((System.Collections.IEnumerable)Payload.Body(result)).Cast<object>().ToList();

    // --- Names and order ------------------------------------------------

    [Fact]
    public async Task Patients_are_listed_surname_first()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin");

        var row = Rows(await Console().GetOrders(null, Departments.Laboratory, null)).Single();

        Assert.Equal("Dela Cruz, Juan", Payload.Value<string>(row, "patientName"));
        Assert.Equal("Dela Cruz", Payload.Value<string>(row, "patientLastName"));
        Assert.Equal("Juan", Payload.Value<string>(row, "patientFirstName"));
    }

    [Fact]
    public async Task Orders_come_back_A_to_Z_by_surname_then_first_name()
    {
        foreach (var (first, last) in new[]
                 {
                     ("Zoe", "Santos"),
                     ("Juan", "Dela Cruz"),
                     ("Ana", "Santos"),
                     ("Bea", "Abad")
                 })
        {
            var patient = _clinic.AddPatient(first, last);
            _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin");
        }

        var names = Rows(await Console().GetOrders(null, Departments.Laboratory, null))
            .Select(r => Payload.Value<string>(r, "patientName"))
            .ToArray();

        Assert.Equal(
            new[] { "Abad, Bea", "Dela Cruz, Juan", "Santos, Ana", "Santos, Zoe" },
            names);
    }

    [Fact]
    public async Task A_compound_surname_sorts_as_one_name()
    {
        // Split on spaces, "Dela Cruz" would sort under C and land between
        // these two. Sorted on the stored surname it does not.
        foreach (var (first, last) in new[] { ("Ana", "Cruz"), ("Juan", "Dela Cruz"), ("Bea", "Espino") })
        {
            var patient = _clinic.AddPatient(first, last);
            _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin");
        }

        var names = Rows(await Console().GetOrders(null, Departments.Laboratory, null))
            .Select(r => Payload.Value<string>(r, "patientName"))
            .ToArray();

        Assert.Equal(new[] { "Cruz, Ana", "Dela Cruz, Juan", "Espino, Bea" }, names);
    }

    [Fact]
    public async Task A_filtered_list_is_still_in_order()
    {
        foreach (var (first, last) in new[] { ("Zoe", "Santos"), ("Bea", "Abad"), ("Ana", "Reyes") })
        {
            var patient = _clinic.AddPatient(first, last);
            _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin", "Collected");
        }

        // One more that the filter should leave out.
        var released = _clinic.AddPatient("Aaa", "Aaa");
        _clinic.AddOrder(released, Departments.Laboratory, "Hemoglobin", "Released");

        var names = Rows(await Console()
                .GetOrders(LabStages.InProgress, Departments.Laboratory, null))
            .Select(r => Payload.Value<string>(r, "patientName"))
            .ToArray();

        Assert.Equal(new[] { "Abad, Bea", "Reyes, Ana", "Santos, Zoe" }, names);
    }

    // --- Stage tabs -----------------------------------------------------

    [Fact]
    public void The_laboratory_console_offers_no_reading_tab()
    {
        var body = Payload.Body(Console().GetStages(Departments.Laboratory));
        var stages = Payload.Value<string[]>(body, "stages");

        Assert.DoesNotContain(LabStages.ForReading, stages);
        Assert.Equal(LabStages.AllOrders, stages[^1]);
        Assert.Equal(LabStages.InProgress, Payload.Value<string>(body, "defaultStage"));
        Assert.False(Payload.Value<bool>(body, "hasReadingStage"));
    }

    [Theory]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.HeartStation)]
    public void Imaging_and_the_heart_station_still_offer_one(string department)
    {
        var body = Payload.Body(Console().GetStages(department));
        var stages = Payload.Value<string[]>(body, "stages");

        Assert.Contains(LabStages.ForReading, stages);
        Assert.Equal(LabStages.AllOrders, stages[^1]);
        Assert.True(Payload.Value<bool>(body, "hasReadingStage"));
    }

    // --- Saving a reading -----------------------------------------------

    [Fact]
    public async Task Collecting_a_specimen_puts_a_laboratory_order_In_Progress()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin");

        await Console().CollectSpecimen(order.Id);

        var row = Rows(await Console().GetOrders(null, Departments.Laboratory, null)).Single();
        Assert.Equal(LabStages.InProgress, Payload.Value<string>(row, "stage"));
    }

    [Fact]
    public async Task Saving_a_laboratory_reading_leaves_the_order_In_Progress()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin", "Collected");

        var saved = await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "Within normal limits", false, "medtech"));

        Assert.Equal(LabStages.InProgress, Payload.Value<string>(Payload.Body(saved), "stage"));

        var row = Rows(await Console().GetOrders(null, Departments.Laboratory, null)).Single();
        Assert.Equal(LabStages.InProgress, Payload.Value<string>(row, "stage"));

        // The stored status is untouched by the change of label, so release
        // and everything keyed on it still work as before.
        Assert.Equal("Resulted", _clinic.Db.LabOrders.AsNoTracking()
            .Single(o => o.Id == order.Id).Status);
    }

    [Theory]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.HeartStation)]
    public async Task Saving_a_reading_elsewhere_sends_it_For_Reading(string department)
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, department, "Chest X-Ray", "Collected");

        var saved = await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "No acute findings", false, "radtech"));

        Assert.Equal(LabStages.ForReading, Payload.Value<string>(Payload.Body(saved), "stage"));
    }

    [Fact]
    public async Task A_saved_laboratory_reading_is_still_there_to_open()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin", "Collected");

        await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "Within normal limits", false, "medtech"));

        var body = Payload.Body(await Console().GetOrder(order.Id));
        Assert.Equal("Within normal limits", Payload.Value<string>(body, "NarrativeFindings"));
        Assert.Equal(LabStages.InProgress, Payload.Value<string>(body, "stage"));
    }

    [Fact]
    public async Task An_encoded_laboratory_order_shows_under_In_Progress()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin", "Collected");

        await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "Within normal limits", false, "medtech"));

        Assert.Single(Rows(await Console()
            .GetOrders(LabStages.InProgress, Departments.Laboratory, null)));

        // And under nothing that would imply it is finished.
        Assert.Empty(Rows(await Console()
            .GetOrders(LabStages.Completed, Departments.Laboratory, null)));
        Assert.Empty(Rows(await Console()
            .GetOrders(LabStages.ForReading, Departments.Laboratory, null)));
    }

    // --- Studies the patient has only booked ----------------------------

    [Fact]
    public async Task A_booked_study_shows_on_the_pending_tab()
    {
        var patient = _clinic.AddPatient("Trae", "Young");
        _clinic.AddOrder(patient, Departments.Imaging, "Ultrasound", LabOrder.BookedStatus);

        var row = Rows(await Console().GetOrders(LabStages.Pending, Departments.Imaging, null)).Single();

        // On the board where the department can see it, badged as a booking
        // so nobody starts a scan whose patient is not here.
        Assert.Equal(LabStages.Booked, Payload.Value<string>(row, "stage"));
    }

    [Fact]
    public async Task Starting_a_booked_study_is_what_starts_charging_for_it()
    {
        var patient = _clinic.AddPatient("Trae", "Young");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Ultrasound", LabOrder.BookedStatus);
        order.ChargedAmount = 1200m;
        _clinic.Db.SaveChanges();

        var visit = _clinic.Db.Visits.Single(v => v.Id == order.VisitId);
        VisitCharges.RecomputeOrders(visit, new[] { order });
        _clinic.Db.SaveChanges();
        Assert.Equal(0m, visit.TotalAmount);

        await Console().CollectSpecimen(order.Id);

        // The sonologist starting the study is itself proof the patient is
        // here, even if nobody moved the appointment along.
        _clinic.Db.ChangeTracker.Clear();
        var after = _clinic.Db.Visits.Single(v => v.Id == order.VisitId);
        Assert.Equal(1200m, after.TotalAmount);
        Assert.Equal("Unpaid", after.PaymentStatus);
    }
}
