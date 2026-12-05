using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Lis;
using ProCreateApi.Services.Queue;

namespace ProCreateApi.Tests;

/// <summary>
/// A patient's personal details belong to the front desk. A doctor works in
/// the chart; an administrator manages the system; neither corrects a
/// surname or a contact number.
/// </summary>
public class PatientPersonalInfoTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    public void Dispose() => _clinic.Dispose();

    [Fact]
    public async Task Only_a_secretary_may_save_personal_details()
    {
        var update = EndpointPolicy.Action<PatientsController>(nameof(PatientsController.Update));

        Assert.True(await EndpointPolicy.Allows(update,
            TestClinic.Account(3, "front.desk", Roles.Secretary)));

        Assert.False(await EndpointPolicy.Allows(update,
            TestClinic.Account(41, "dr.reyes", Roles.Doctor)));
        Assert.False(await EndpointPolicy.Allows(update,
            TestClinic.Account(1, "root", Roles.SuperAdmin)));
        Assert.False(await EndpointPolicy.Allows(update,
            TestClinic.Account(2, "clinic.admin", Roles.Admin)));
        Assert.False(await EndpointPolicy.Allows(update,
            TestClinic.Account(4, "tech", Roles.Staff)));
        Assert.False(await EndpointPolicy.Allows(update,
            TestClinic.Account(5, "till", Roles.Cashier)));
    }

    [Fact]
    public async Task Viewing_a_patient_is_open_to_every_signed_in_account()
    {
        // The requirement changes who may edit, not who may look.
        var read = EndpointPolicy.Action<PatientsController>(nameof(PatientsController.GetById));

        Assert.True(await EndpointPolicy.Allows(read,
            TestClinic.Account(41, "dr.reyes", Roles.Doctor)));
        Assert.True(await EndpointPolicy.Allows(read,
            TestClinic.Account(1, "root", Roles.SuperAdmin)));
    }

    [Fact]
    public async Task A_saved_correction_is_written_down_against_the_account_that_made_it()
    {
        var patient = _clinic.AddPatient("Juana", "Dela Cruz");

        var controller = TestClinic.As(
            new PatientsController(_clinic.Db, new NoLis(), new QueueAllocator(_clinic.Db),
                _clinic.Audit()),
            TestClinic.Account(3, "front.desk", Roles.Secretary));

        var edited = new Patient
        {
            FirstName = "Juan",
            LastName = "Dela Cruz",
            DateOfBirth = patient.DateOfBirth,
            Gender = "Male",
            ContactNumber = "0917 000 0000"
        };

        await controller.Update(patient.Id, edited);

        var saved = _clinic.Db.Patients.AsNoTracking().Single(p => p.Id == patient.Id);
        Assert.Equal("Juan", saved.FirstName);

        var entry = _clinic.Db.AuditLogs.Single(a =>
            a.EntityType == AuditEntities.Patient && a.EntityId == patient.Id);
        Assert.Equal(Roles.Secretary, entry.PerformedByRole);
        Assert.Equal(3, entry.PerformedByUserId);
    }

    /// <summary>The LIS is not what is under test here, so nothing is sent.</summary>
    private sealed class NoLis : ILisService
    {
        public Task SendOrderAsync(LabOrder order, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RetryOrderAsync(int labOrderId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task SendPatientAsync(Patient patient, bool isUpdate = false,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task ProcessInboundResultAsync(Hl7Parser message,
            CancellationToken ct = default) => Task.CompletedTask;

        public LisConnectionInfo GetConnectionInfo() => new(false, "", 0, 0);
    }
}
