using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Inventory;

namespace ProCreateApi.Tests;

/// <summary>
/// Images filed against a diagnostic order.
///
/// The two things worth holding onto are that an image belongs to one
/// patient's order and nobody else's, and that re-saving a reading never
/// loses one.
/// </summary>
public class LabOrderImageTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    public void Dispose() => _clinic.Dispose();

    private LabController Console() =>
        TestClinic.As(
            new LabController(_clinic.Db, new InventoryLedger(_clinic.Db), _clinic.Audit()),
            TestClinic.Account(4, "radtech", Roles.Staff));

    private static IFormFile File(string name, string contentType, int bytes = 64)
    {
        var content = new byte[bytes];
        Array.Fill(content, (byte)0x42);
        return new FormFile(new MemoryStream(content), 0, content.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static List<object> Images(IActionResult result)
    {
        var data = Payload.Value(Payload.Body(result), "data")!;
        return ((System.Collections.IEnumerable)data).Cast<object>().ToList();
    }

    // --- Uploading ------------------------------------------------------

    [Theory]
    [InlineData("scan.jpg", "image/jpeg")]
    [InlineData("scan.png", "image/png")]
    [InlineData("scan.JPEG", "application/octet-stream")]
    public async Task A_valid_image_is_filed_against_the_order(string name, string contentType)
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        var result = await Console().UploadOrderImage(order.Id, File(name, contentType), "AP view");

        Assert.Equal(200, Payload.StatusOf(result));

        var saved = _clinic.Db.LabOrderImages.Single();
        Assert.Equal(order.Id, saved.LabOrderId);
        Assert.Equal(patient.Id, saved.PatientId);
        Assert.Equal("AP view", saved.Caption);
        Assert.NotEmpty(saved.Content);
    }

    [Theory]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("animation.gif", "image/gif")]
    [InlineData("notes.txt", "text/plain")]
    public async Task An_unsupported_file_is_refused(string name, string contentType)
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        var result = await Console().UploadOrderImage(order.Id, File(name, contentType), null);

        Assert.Equal(400, Payload.StatusOf(result));
        Assert.False(await _clinic.Db.LabOrderImages.AnyAsync());
    }

    [Fact]
    public async Task An_empty_upload_is_refused()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        Assert.Equal(400, Payload.StatusOf(
            await Console().UploadOrderImage(order.Id, null, null)));
    }

    [Fact]
    public async Task An_oversized_image_is_refused()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        var tooBig = File("huge.jpg", "image/jpeg", (int)LabImaging.MaxBytes + 1);

        Assert.Equal(400, Payload.StatusOf(
            await Console().UploadOrderImage(order.Id, tooBig, null)));
        Assert.False(await _clinic.Db.LabOrderImages.AnyAsync());
    }

    [Fact]
    public async Task A_test_that_files_no_images_refuses_one()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, "Hemoglobin", "Collected");

        Assert.Equal(400, Payload.StatusOf(
            await Console().UploadOrderImage(order.Id, File("scan.jpg", "image/jpeg"), null)));
    }

    [Theory]
    [InlineData("IUI")]
    [InlineData("Semen Analysis")]
    public async Task The_two_laboratory_studies_that_produce_images_accept_them(string testName)
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Laboratory, testName, "Collected");

        Assert.Equal(200, Payload.StatusOf(
            await Console().UploadOrderImage(order.Id, File("scan.jpg", "image/jpeg"), null)));
    }

    [Fact]
    public async Task A_released_result_takes_no_more_images()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Released");

        Assert.Equal(409, Payload.StatusOf(
            await Console().UploadOrderImage(order.Id, File("scan.jpg", "image/jpeg"), null)));
    }

    // --- Reading back ---------------------------------------------------

    [Fact]
    public async Task An_image_comes_back_under_its_own_order_only()
    {
        var one = _clinic.AddPatient("Juan", "Dela Cruz");
        var other = _clinic.AddPatient("Maria", "Santos");
        var mine = _clinic.AddOrder(one, Departments.Imaging, "Chest X-Ray", "Collected");
        var theirs = _clinic.AddOrder(other, Departments.Imaging, "Chest X-Ray", "Collected");

        await Console().UploadOrderImage(mine.Id, File("scan.jpg", "image/jpeg"), null);
        var image = _clinic.Db.LabOrderImages.Single();

        var served = await Console().GetOrderImage(mine.Id, image.Id);
        Assert.IsType<FileContentResult>(served);

        // The same image id asked for under another patient's order is simply
        // not there - the order is part of the lookup.
        var crossed = await Console().GetOrderImage(theirs.Id, image.Id);
        Assert.IsType<NotFoundResult>(crossed);
    }

    [Fact]
    public async Task An_image_is_never_served_as_a_plain_file_path()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        await Console().UploadOrderImage(order.Id, File("scan.jpg", "image/jpeg"), null);
        var saved = _clinic.Db.LabOrderImages.Single();

        // The bytes live in the row, so there is no URL to leak and nothing
        // on disk to reach around the endpoint for.
        Assert.NotEmpty(saved.Content);
        Assert.Null(saved.GetType().GetProperty("Url"));
        Assert.Null(saved.GetType().GetProperty("Path"));
    }

    // --- Surviving an edit ----------------------------------------------

    [Fact]
    public async Task Re_saving_the_reading_keeps_the_images()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        await Console().UploadOrderImage(order.Id, File("first.jpg", "image/jpeg"), null);
        await Console().UploadOrderImage(order.Id, File("second.png", "image/png"), null);

        await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "No acute findings", false, "radtech"));
        await Console().EncodeResults(order.Id,
            new EncodeResultsRequest(null, null, "Corrected: no acute findings", false, "radtech"));

        Assert.Equal(2, await _clinic.Db.LabOrderImages.CountAsync(i => i.LabOrderId == order.Id));
        Assert.Equal(2, Images(await Console().GetOrderImages(order.Id)).Count);
    }

    [Fact]
    public async Task Removing_an_image_is_written_down()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var order = _clinic.AddOrder(patient, Departments.Imaging, "Chest X-Ray", "Collected");

        await Console().UploadOrderImage(order.Id, File("scan.jpg", "image/jpeg"), null);
        var image = _clinic.Db.LabOrderImages.Single();

        var removed = await Console().DeleteOrderImage(order.Id, image.Id);

        Assert.Equal(204, Payload.StatusOf(removed));
        Assert.False(await _clinic.Db.LabOrderImages.AnyAsync());

        var entry = _clinic.Db.AuditLogs.Single(a => a.EntityType == AuditEntities.LabOrderImage);
        Assert.Equal(AuditActions.Deleted, entry.Action);
        Assert.Equal(patient.Id, entry.PatientId);
    }

    [Fact]
    public async Task An_order_that_does_not_exist_has_no_images()
    {
        Assert.Equal(404, Payload.StatusOf(await Console().GetOrderImages(9999)));
    }
}
