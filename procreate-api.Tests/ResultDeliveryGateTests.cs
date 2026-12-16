using Microsoft.AspNetCore.Mvc;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Email;
using ProCreateApi.Services.Pdf;

namespace ProCreateApi.Tests;

/// <summary>
/// Whether an unpaid result can leave the clinic.
///
/// Release is where the money is checked, but an administrator may waive it
/// so a clinician can read a result the patient has not paid for. That waiver
/// covers the reading. It does not cover handing the patient the official
/// sheet or mailing it to them, which is what a third party relies on — so
/// the money is checked again at the point the document goes out.
/// </summary>
public class ResultDeliveryGateTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Admin =
        TestClinic.Account(1, "admin", Roles.Admin);

    /// <summary>Configured, so the refusal under test is never the mail server's.</summary>
    private sealed class StubEmail : IEmailSender
    {
        public bool IsConfigured => true;
        public List<string> Sent { get; } = new();

        public Task<EmailResult> SendAsync(
            string toAddress, string subject, string htmlBody,
            IEnumerable<EmailAttachment>? attachments = null,
            CancellationToken cancellationToken = default)
        {
            Sent.Add(toAddress);
            return Task.FromResult(EmailResult.Ok());
        }
    }

    private sealed class Fixture : IDisposable
    {
        public TestClinic Clinic { get; } = new();
        public StubEmail Email { get; } = new();
        public Patient Patient { get; }
        public Doctor Doctor { get; }
        public LabOrder Order { get; }

        public Fixture(decimal charged, decimal paid)
        {
            Patient = Clinic.AddPatient("Maria", "Santos");
            Patient.Email = "maria@example.test";
            Doctor = Clinic.AddDoctor();

            Order = Clinic.AddOrder(Patient, Departments.Imaging, "Pelvic Ultrasound");
            Order.Status = "Released";
            Order.ReleasedAt = DateTime.UtcNow;
            Order.ChargedAmount = charged;
            Order.AmountPaid = paid;
            Order.NarrativeFindings = "Normal study.";
            Order.ResultedBy = "Dr. Reyes";

            var visit = Clinic.Db.Visits.First(v => v.Id == Order.VisitId);
            visit.TotalAmount = charged;
            visit.AmountPaid = paid;
            visit.PaymentStatus = paid >= charged ? "Paid" : "Unpaid";

            Clinic.Db.SaveChanges();
        }

        public ResultDeliveryController Delivery()
        {
            var env = new FakeEnvironment();
            return TestClinic.As(
                new ResultDeliveryController(
                    Clinic.Db, Email, new ClinicSettings(), env, new ResultSheetPdf(env)),
                Admin);
        }

        public void Dispose() => Clinic.Dispose();
    }

    // ------------------------------------------------------------------
    // The printed sheet
    // ------------------------------------------------------------------

    [Fact]
    public async Task An_unpaid_result_has_no_sheet_to_print()
    {
        using var f = new Fixture(charged: 1300, paid: 0);

        var result = await f.Delivery().SingleResultSheet(f.Order.Id);

        Assert.Equal(409, Payload.StatusOf(result));
        Assert.True(Payload.Value<bool>(Payload.Body(result), "requiresPayment"));
    }

    [Fact]
    public async Task A_part_paid_result_has_no_sheet_either()
    {
        using var f = new Fixture(charged: 1300, paid: 800);

        var result = await f.Delivery().SingleResultSheet(f.Order.Id);

        Assert.Equal(409, Payload.StatusOf(result));
        Assert.Equal(500m, Payload.Value<decimal>(Payload.Body(result), "balance"));
    }

    [Fact]
    public async Task A_paid_result_prints()
    {
        using var f = new Fixture(charged: 1300, paid: 1300);

        var result = await f.Delivery().SingleResultSheet(f.Order.Id);

        var file = Assert.IsAssignableFrom<FileContentResult>(result);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.NotEmpty(file.FileContents);
    }

    // ------------------------------------------------------------------
    // Emailing and the printed package
    // ------------------------------------------------------------------

    [Fact]
    public async Task An_unpaid_result_is_not_emailed()
    {
        using var f = new Fixture(charged: 1300, paid: 0);

        var result = await f.Delivery().Send(f.Patient.Id, new ResultDeliveryController.SendRequest(
            new List<int> { f.Order.Id }, new List<int>(), f.Doctor.Id, false, null, null, false));

        Assert.Equal(409, Payload.StatusOf(result));
        Assert.Empty(f.Email.Sent);
    }

    [Fact]
    public async Task An_unpaid_result_cannot_be_packaged_for_printing()
    {
        using var f = new Fixture(charged: 1300, paid: 0);

        var result = await f.Delivery().BuildPackage(f.Patient.Id,
            new ResultDeliveryController.PackageRequest(
                new List<int> { f.Order.Id }, new List<int>(), f.Doctor.Id, false));

        Assert.Equal(409, Payload.StatusOf(result));
    }

    [Fact]
    public async Task The_refusal_names_the_test_and_what_it_owes()
    {
        using var f = new Fixture(charged: 1300, paid: 0);

        var result = await f.Delivery().BuildPackage(f.Patient.Id,
            new ResultDeliveryController.PackageRequest(
                new List<int> { f.Order.Id }, new List<int>(), f.Doctor.Id, false));

        var message = Payload.Value<string>(Payload.Body(result), "message");

        Assert.Contains("Pelvic Ultrasound", message);
        Assert.Contains("1,300.00", message);
    }

    [Fact]
    public async Task A_paid_result_is_listed_as_sendable()
    {
        using var f = new Fixture(charged: 1300, paid: 1300);

        var body = Payload.Body(await f.Delivery().GetAvailable(f.Patient.Id));
        var orders = Payload.Value<System.Collections.IEnumerable>(body, "labResults")
            .Cast<object>().ToList();

        Assert.Single(orders);
        Assert.True(Payload.Value<bool>(orders[0], "settled"));
    }

    [Fact]
    public async Task An_unpaid_result_is_listed_but_marked_unsettled()
    {
        // Listed rather than hidden: whoever is at the screen should see the
        // result exists and why it cannot go out.
        using var f = new Fixture(charged: 1300, paid: 0);

        var body = Payload.Body(await f.Delivery().GetAvailable(f.Patient.Id));
        var orders = Payload.Value<System.Collections.IEnumerable>(body, "labResults")
            .Cast<object>().ToList();

        Assert.Single(orders);
        Assert.False(Payload.Value<bool>(orders[0], "settled"));
        Assert.Equal(1300m, Payload.Value<decimal>(orders[0], "balance"));
    }
}
