using Microsoft.EntityFrameworkCore;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Billing;

namespace ProCreateApi.Services.Appointments;

/// <summary>
/// Turns a patient arriving for a procedure into work the diagnostic console
/// can see.
///
/// The two boards never met. The Procedures calendar booked appointments and
/// the Diagnostics console listed lab orders, and nothing in the system turned
/// one into the other - <c>AppointmentsController</c> did not mention
/// <see cref="Visit"/> or <see cref="LabOrder"/> anywhere. So an ultrasound
/// could be booked, the patient could arrive and be scanned, and the imaging
/// tab would still be empty: no order to read, nowhere to file the images,
/// nothing to print for them.
///
/// The order is raised on arrival rather than on booking. A booking is an
/// intention about a future day, and a visit dated the day it was made would
/// be wrong about when the work happened and would start the clock on money
/// owed for a scan nobody has had yet.
/// </summary>
public class ProcedureOrdering
{
    private readonly AppDbContext _db;

    public ProcedureOrdering(AppDbContext db) { _db = db; }

    /// <summary>
    /// Statuses that mean the patient is here. Mirrors how the batch board
    /// decides <c>HasArrived</c>.
    /// </summary>
    public static bool HasArrived(string? status) =>
        status is "CheckedIn" or "InProgress" or "Completed";

    /// <summary>
    /// Raises the diagnostic order for an arriving procedure, if there is not
    /// one already. Safe to call on every status change: checking a patient in
    /// twice, or moving them on to InProgress, finds the existing order and
    /// leaves it alone.
    ///
    /// Answers null when there is nothing to raise - the appointment is not a
    /// procedure, the patient has not arrived, or the service has no orderable
    /// test. It does not save; the caller commits, so the order and whatever
    /// moved the appointment land together.
    /// </summary>
    public async Task<LabOrder?> EnsureOrderAsync(Appointment appointment)
    {
        if (!ProcedureServices.IsProcedure(appointment.Service)) return null;
        if (!HasArrived(appointment.Status)) return null;

        var test = await _db.LabTests
            .FirstOrDefaultAsync(t => t.IsActive && t.Name.ToLower() == appointment.Service.ToLower());

        // No test means the service was retired or renamed out from under the
        // booking vocabulary. Nothing to raise, and refusing the check-in over
        // it would strand a patient who is standing at the desk.
        if (test is null) return null;

        var visit = await VisitForAsync(appointment);

        var existing = visit.LabOrders.FirstOrDefault(o =>
            o.LabTestId == test.Id && VisitCharges.IsChargeable(o));
        if (existing is not null) return existing;

        var order = new LabOrder
        {
            VisitId = visit.Id,
            LabTestId = test.Id,
            Status = "Ordered",
            ChargedAmount = test.Price,
            SpecimenBarcode = $"SPX-{DateTime.Now:yyyyMMddHHmmss}-{appointment.Id}-{test.Id}"
        };

        // Snapshotted BEFORE the order is tracked. EF puts a new order on the
        // visit's collection itself, so reading it afterwards and appending
        // the order again counts the test twice and doubles the visit total.
        var allOrders = visit.LabOrders.ToList();
        allOrders.Add(order);

        _db.LabOrders.Add(order);
        VisitCharges.RecomputeOrders(visit, allOrders);

        return order;
    }

    /// <summary>
    /// The visit this procedure belongs on: the patient's open visit for the
    /// day if they have one, so a patient booked for a scan and bloods on the
    /// same morning is billed once and settles once, rather than being given a
    /// second visit to pay for.
    /// </summary>
    private async Task<Visit> VisitForAsync(Appointment appointment)
    {
        var day = appointment.ScheduledAt.Date;

        var visit = await _db.Visits
            .Include(v => v.LabOrders)
            .Include(v => v.Charges)
            .FirstOrDefaultAsync(v => v.PatientId == appointment.PatientId
                                   && v.VisitDate.Date == day
                                   && v.Status != "Cancelled");

        if (visit is not null) return visit;

        var doctor = await _db.Doctors.FindAsync(appointment.DoctorId);
        var count = await _db.Visits.CountAsync();

        visit = new Visit
        {
            VisitCode = $"VS-{DateTime.Now:yyyyMMdd}-{(count + 1):D4}",
            PatientId = appointment.PatientId,
            VisitDate = appointment.ScheduledAt,
            ReferringPhysician = doctor is null
                ? string.Empty
                : $"Dr. {doctor.FirstName} {doctor.LastName}".Trim(),
            ReferringDoctorId = appointment.DoctorId,
            Purpose = appointment.Service,
            Status = "Processing"
        };

        _db.Visits.Add(visit);
        await _db.SaveChangesAsync();   // the order below needs the visit's id

        return visit;
    }
}
