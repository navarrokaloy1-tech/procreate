using System.Reflection;
using System.Security.Claims;
using ProCreateApi.Controllers;
using ProCreateApi.Models;

namespace ProCreateApi.Tests;

/// <summary>
/// Two roles that look but do not touch.
///
/// A med tech and the front desk both need Inventory open in front of them —
/// what is left on the shelf, what expires when, which supplier it came from
/// — without being able to change any of it, so a count is only ever
/// corrected by one pair of hands. And a med tech needs the calendar to see
/// who is coming and what for, while booking, moving and cancelling stay
/// with the desk and the doctors.
///
/// Reading is deliberately left open to every signed-in account: these pin
/// down that the writing is not.
/// </summary>
public class ViewOnlyRoleTests
{
    private static ClaimsPrincipal MedTech => TestClinic.Account(4, "tech", Roles.Staff);
    private static ClaimsPrincipal FrontDesk => TestClinic.Account(3, "front.desk", Roles.Secretary);
    private static ClaimsPrincipal Administrator => TestClinic.Account(2, "clinic.admin", Roles.Admin);
    private static ClaimsPrincipal Doctor => TestClinic.Account(41, "dr.reyes", Roles.Doctor);
    private static ClaimsPrincipal Till => TestClinic.Account(5, "till", Roles.Cashier);

    private static MethodInfo Stock(string action) =>
        EndpointPolicy.Action<InventoryController>(action);

    private static MethodInfo Calendar(string action) =>
        EndpointPolicy.Action<AppointmentsController>(action);

    private static MethodInfo Blocks(string action) =>
        EndpointPolicy.Action<AppointmentBatchesController>(action);

    // --- Inventory ------------------------------------------------------

    [Theory]
    [InlineData(nameof(InventoryController.CreateItem))]
    [InlineData(nameof(InventoryController.UpdateItem))]
    [InlineData(nameof(InventoryController.AdjustStock))]
    [InlineData(nameof(InventoryController.StockIn))]
    [InlineData(nameof(InventoryController.StockOut))]
    [InlineData(nameof(InventoryController.DeleteItem))]
    [InlineData(nameof(InventoryController.CreateCategory))]
    [InlineData(nameof(InventoryController.DeleteCategory))]
    [InlineData(nameof(InventoryController.CreateSupplier))]
    public async Task Only_the_administrator_writes_to_the_shelves(string action)
    {
        var endpoint = Stock(action);

        Assert.True(await EndpointPolicy.Allows(endpoint, Administrator));

        Assert.False(await EndpointPolicy.Allows(endpoint, MedTech));
        Assert.False(await EndpointPolicy.Allows(endpoint, FrontDesk));
        Assert.False(await EndpointPolicy.Allows(endpoint, Doctor));
        Assert.False(await EndpointPolicy.Allows(endpoint, Till));
    }

    [Theory]
    [InlineData(nameof(InventoryController.GetSummary))]
    [InlineData(nameof(InventoryController.GetItems))]
    [InlineData(nameof(InventoryController.GetMovements))]
    [InlineData(nameof(InventoryController.GetBatches))]
    [InlineData(nameof(InventoryController.GetCategories))]
    [InlineData(nameof(InventoryController.GetSuppliers))]
    public async Task Reading_the_shelves_stays_open(string action)
    {
        var endpoint = Stock(action);

        // The point of the change: they keep the page, they lose the buttons.
        Assert.True(await EndpointPolicy.Allows(endpoint, MedTech));
        Assert.True(await EndpointPolicy.Allows(endpoint, FrontDesk));
    }

    // --- Appointments ---------------------------------------------------

    [Theory]
    [InlineData(nameof(AppointmentsController.Create))]
    [InlineData(nameof(AppointmentsController.Update))]
    [InlineData(nameof(AppointmentsController.UpdateStatus))]
    [InlineData(nameof(AppointmentsController.Archive))]
    [InlineData(nameof(AppointmentsController.Delete))]
    public async Task A_med_tech_does_not_run_the_calendar(string action)
    {
        var endpoint = Calendar(action);

        Assert.False(await EndpointPolicy.Allows(endpoint, MedTech));

        // The desk and the doctors still do.
        Assert.True(await EndpointPolicy.Allows(endpoint, FrontDesk));
        Assert.True(await EndpointPolicy.Allows(endpoint, Doctor));
        Assert.True(await EndpointPolicy.Allows(endpoint, Administrator));
    }

    [Theory]
    [InlineData(nameof(AppointmentsController.GetAll))]
    [InlineData(nameof(AppointmentsController.GetById))]
    [InlineData(nameof(AppointmentsController.GetSummary))]
    public async Task A_med_tech_still_reads_the_calendar(string action)
    {
        // They have to know who is coming and what for.
        Assert.True(await EndpointPolicy.Allows(Calendar(action), MedTech));
    }

    [Theory]
    [InlineData(nameof(AppointmentBatchesController.Arrange))]
    [InlineData(nameof(AppointmentBatchesController.Create))]
    [InlineData(nameof(AppointmentBatchesController.Update))]
    [InlineData(nameof(AppointmentBatchesController.Delete))]
    [InlineData(nameof(AppointmentBatchesController.UpdateDayTimes))]
    [InlineData(nameof(AppointmentBatchesController.SetDayBlocks))]
    [InlineData(nameof(AppointmentBatchesController.SetSlotTime))]
    [InlineData(nameof(AppointmentBatchesController.SetSlotNote))]
    [InlineData(nameof(AppointmentBatchesController.SetSlotDuration))]
    [InlineData(nameof(AppointmentBatchesController.ReplaceTemplates))]
    public async Task A_med_tech_does_not_arrange_the_day(string action)
    {
        var endpoint = Blocks(action);

        // Splitting the day into blocks and moving patients between them is
        // the same authority as booking them in the first place.
        Assert.False(await EndpointPolicy.Allows(endpoint, MedTech));
        Assert.True(await EndpointPolicy.Allows(endpoint, FrontDesk));
    }

    [Fact]
    public async Task A_med_tech_still_reads_the_day()
    {
        Assert.True(await EndpointPolicy.Allows(
            Blocks(nameof(AppointmentBatchesController.GetDay)), MedTech));
    }

    // --- What the change must not have touched ---------------------------

    [Fact]
    public async Task The_reception_queue_is_untouched()
    {
        // A med tech calls the next patient through; that is the queue, not
        // the calendar, and it was never part of this.
        var update = EndpointPolicy.Action<QueueController>(
            nameof(QueueController.UpdateStatus));

        Assert.True(await EndpointPolicy.Allows(update, MedTech));
    }

    [Fact]
    public async Task Diagnostic_work_is_untouched()
    {
        // Starting a study is how a med tech records that the patient is
        // here, now that the calendar will not let them.
        var collect = EndpointPolicy.Action<LabController>(
            nameof(LabController.CollectSpecimen));

        Assert.True(await EndpointPolicy.Allows(collect, MedTech));
    }
}
