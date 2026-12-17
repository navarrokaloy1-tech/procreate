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
/// The order is raised as soon as the scan is booked, so the department can
/// see what its day holds rather than finding out when the patient walks in.
/// A booking is still only an intention, though, so it is raised as
/// <see cref="LabOrder.BookedStatus"/>: on the board, off the bill. Arriving
/// turns it into an ordinary order, and that is the moment the clinic starts
/// being owed for it - billing from the booking would put a scan nobody has
/// had on the patient's balance.
/// </summary>
public class ProcedureOrdering
{
    private readonly AppDbContext _db;

    public ProcedureOrdering(AppDbContext db) { _db = db; }

    /// <summary>
    /// Statuses that mean the patient is here. Mirrors how the batch board
    /// decides <c>HasArrived</c>.
    /// </summary>
    public static readonly string[] ArrivedStatuses =
    {
        "CheckedIn", "InProgress", "Completed"
    };

    /// <summary>Whether that appointment status means the patient turned up.</summary>
    public static bool HasArrived(string? status) =>
        status is not null && ArrivedStatuses.Contains(status);

    /// <summary>
    /// Statuses that mean the booking came to nothing. A study raised for one
    /// of these is cancelled rather than left waiting, so the board is not
    /// slowly filled with scans that will never happen.
    /// </summary>
    public static readonly string[] AbandonedStatuses =
    {
        "Cancelled", "NoShow"
    };

    /// <summary>Whether that appointment status means the booking is off.</summary>
    public static bool WasAbandoned(string? status) =>
        status is not null && AbandonedStatuses.Contains(status);

    /// <summary>
    /// Raises, promotes or cancels the diagnostic order behind one booking,
    /// and answers it. Safe to call on every write to an appointment: it
    /// works out what the order should look like for the status the booking
    /// is now in and leaves it alone when that is already true.
    ///
    /// Booked, and the patient is not here yet, so the study waits on the
    /// board without being charged for. Arrived, and it becomes an ordinary
    /// order the department works through and the cashier can take money
    /// for. Cancelled or a no-show, and a study still only booked is
    /// cancelled with it.
    ///
    /// Answers null when there is nothing to raise - not a procedure, no
    /// orderable test, or a booking that was called off before anything was
    /// raised for it. It does not save; the caller commits, so the order and
    /// whatever moved the appointment land together.
    /// </summary>
    public async Task<LabOrder?> EnsureOrderAsync(Appointment appointment)
    {
        if (!ProcedureServices.IsProcedure(appointment.Service)) return null;

        var test = await _db.LabTests
            .FirstOrDefaultAsync(t => t.IsActive && t.Name.ToLower() == appointment.Service.ToLower());

        // No test means the service was retired or renamed out from under the
        // booking vocabulary. Nothing to raise, and refusing the booking over
        // it would strand a patient who is standing at the desk.
        if (test is null) return null;

        var abandoned = WasAbandoned(appointment.Status);

        // A booking that is already off gets no visit built for it. Only one
        // that was raised earlier, and so already has a visit, is followed up.
        var visit = await VisitForAsync(appointment, create: !abandoned);
        if (visit is null) return null;

        var existing = visit.LabOrders.FirstOrDefault(o =>
            o.LabTestId == test.Id && !((IChargeLine)o).IsCancelled);

        if (existing is not null) return Follow(visit, existing, appointment);
        if (abandoned) return null;

        var order = new LabOrder
        {
            VisitId = visit.Id,
            LabTestId = test.Id,
            Status = HasArrived(appointment.Status) ? "Ordered" : LabOrder.BookedStatus,
            // Snapshotted at booking and kept through arrival: the price the
            // patient was quoted is the price they are asked for, whatever
            // Service Management does to the catalogue in between.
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
    /// Brings a study that was raised earlier into line with where its
    /// booking has got to. Only one that is still booked moves: once the
    /// department has started the work, what happens to the appointment row
    /// is no longer allowed to rewrite it.
    /// </summary>
    private LabOrder Follow(Visit visit, LabOrder order, Appointment appointment)
    {
        if (!order.IsBooked) return order;

        if (WasAbandoned(appointment.Status))
        {
            order.Status = "Cancelled";
            order.CancelledAt = DateTime.UtcNow;
            order.CancelledBy = "system";
            order.CancelReason = $"Appointment {appointment.AppointmentCode} {appointment.Status}";
        }
        else if (HasArrived(appointment.Status))
        {
            // The patient is here, so the clinic is owed for the scan from
            // now on. Recomputing below is what puts it on the visit total.
            order.Status = "Ordered";
        }
        else
        {
            return order;
        }

        VisitCharges.RecomputeOrders(visit, visit.LabOrders.ToList());
        return order;
    }

    /// <summary>
    /// Raises the orders for bookings made before the two boards were joined
    /// up, and answers how many were new.
    ///
    /// <see cref="EnsureOrderAsync"/> only fires as an appointment is
    /// written, so a scan booked - or performed and sent home - before this
    /// existed reached nobody: no study on the board, nowhere to file the
    /// images, nothing to print. One pass on the way up gives those the
    /// order they should have had, each in the state its booking is in.
    ///
    /// Idempotent, so every later start is a no-op: an appointment whose
    /// order is already there is left alone. Archived appointments are
    /// skipped, because taking one off the calendar is how this clinic says
    /// the booking did not happen.
    ///
    /// Each appointment is committed on its own rather than the lot together.
    /// A visit that cannot be built for one patient then costs only that one
    /// study instead of abandoning the whole backlog.
    /// </summary>
    public async Task<int> BackfillAsync()
    {
        var procedures = ProcedureServices.Names.ToList();

        var bookings = await _db.Appointments
            .Where(a => !a.IsArchived && procedures.Contains(a.Service))
            .OrderBy(a => a.ScheduledAt)
            .ToListAsync();

        var raised = 0;

        foreach (var appointment in bookings)
        {
            var order = await EnsureOrderAsync(appointment);

            // EnsureOrderAsync answers the order either way. Only one it has
            // just put on the context is a new study; the rest were already
            // raised on the day and must not be counted again.
            if (order is not null && _db.Entry(order).State == EntityState.Added)
                raised++;

            await _db.SaveChangesAsync();
        }

        return raised;
    }

    /// <summary>
    /// The visit this procedure belongs on: the patient's open visit for the
    /// day if they have one, so a patient booked for a scan and bloods on the
    /// same morning is billed once and settles once, rather than being given a
    /// second visit to pay for. It is dated the day of the scan, not the day
    /// the booking was taken.
    ///
    /// Answers null rather than building one when <paramref name="create"/>
    /// is false, which is how a booking that was called off avoids leaving an
    /// empty visit behind it.
    /// </summary>
    private async Task<Visit?> VisitForAsync(Appointment appointment, bool create)
    {
        var day = appointment.ScheduledAt.Date;

        var visit = await _db.Visits
            .Include(v => v.LabOrders)
            .Include(v => v.Charges)
            .FirstOrDefaultAsync(v => v.PatientId == appointment.PatientId
                                   && v.VisitDate.Date == day
                                   && v.Status != "Cancelled");

        if (visit is not null) return visit;
        if (!create) return null;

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
