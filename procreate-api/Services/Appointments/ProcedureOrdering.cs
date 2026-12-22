using Microsoft.EntityFrameworkCore;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Billing;
using ProCreateApi.Services.Lab;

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

    // ----------------------------------------------------------
    // The other way round: a procedure ordered at the desk
    // ----------------------------------------------------------

    /// <summary>
    /// The mirror of <see cref="EnsureOrderAsync"/>: puts a procedure that was
    /// ordered at the desk onto the Procedures calendar and the batch board.
    ///
    /// A scan can be asked for from either end, and only one end was joined
    /// up. Booked on the calendar, the order above is raised for it. Ordered
    /// at the Cashier Desk — where the clinic registers what a patient is
    /// having today — nothing was ever booked, so the study appeared on the
    /// Diagnostics board while the calendar and the board that runs the day
    /// knew nothing about it. The department could see the work; the people
    /// arranging the day could not, and the patient was on no list.
    ///
    /// Answers the booking behind this study, raising one dated the visit when
    /// there is none. Null when the study is not a procedure, when it has been
    /// cancelled, or when the clinic has no doctor to put a booking against.
    /// It does not save; the caller commits, so the study and its booking land
    /// together.
    /// </summary>
    public async Task<Appointment?> EnsureBookingAsync(LabOrder order)
    {
        var test = order.LabTest ?? await _db.LabTests.FindAsync(order.LabTestId);
        if (test is null || !ProcedureServices.IsProcedure(test.Name)) return null;

        // A study nobody is going to do needs nobody expected for it.
        if (((IChargeLine)order).IsCancelled) return null;

        var visit = order.Visit ?? await _db.Visits.FindAsync(order.VisitId);
        if (visit is null) return null;

        var at = ClinicTimeOf(visit);
        var day = at.Date;
        var next = day.AddDays(1);

        // Matched on patient, procedure and day rather than through a key
        // between the two rows — the same way the order side finds its visit.
        // A patient comes in once that day for that procedure, however many of
        // its studies end up on the visit, so one booking is the honest
        // answer and a second would put them on the board twice.
        var existing = await _db.Appointments.FirstOrDefaultAsync(
            a => !a.IsArchived
              && a.PatientId == visit.PatientId
              && a.Service == test.Name
              && a.ScheduledAt >= day && a.ScheduledAt < next);

        if (existing is not null) return existing;

        // The booking has to point at a doctor. The referring one is whoever
        // the visit names; failing that the clinic's first active doctor,
        // because a procedure is run by the clinic rather than booked against
        // anybody in particular — the Procedures sheet does not even ask for
        // one. Refusing the booking over this would be worse: the study would
        // go back to being invisible, which is the fault being fixed.
        var doctorId = visit.ReferringDoctorId
            ?? await _db.Doctors
                .Where(d => d.IsActive)
                .OrderBy(d => d.Id)
                .Select(d => (int?)d.Id)
                .FirstOrDefaultAsync();

        if (doctorId is null) return null;

        var appointment = new Appointment
        {
            AppointmentCode = await NextCodeAsync(day),
            PatientId = visit.PatientId,
            DoctorId = doctorId.Value,
            Service = test.Name,
            // When the patient was registered is when they are here for it.
            // The Procedures card shows this on a clock the desk can correct
            // afterwards, so it only has to be the right hour to start from.
            ScheduledAt = at,
            Type = "Scheduled",
            Status = BookingStatusFor(order),
            ChiefComplaint = visit.Purpose,
            // Procedures are gathered onto their own card rather than placed
            // in a session block, so this one joins no queue.
            BatchId = null,
            QueuePosition = 0
        };

        _db.Appointments.Add(appointment);
        return appointment;
    }

    /// <summary>
    /// When to expect the patient, for a visit the desk stamped in UTC.
    ///
    /// Two things have to hold, and they pull apart. The hour has to be the
    /// hour the patient was registered: the calendar, the batch board and
    /// every rule that reads a booking work in the clinic's own wall-clock
    /// time, so a stamp copied across untouched put a patient registered at
    /// ten past two onto the board at ten past six.
    ///
    /// But the day has to stay the visit's own day. That is the day the
    /// Diagnostics board files the study under, and the day the order side
    /// matches a visit by — move the booking to the next one and that side
    /// finds no visit for it, builds a second, and raises a second charge for
    /// work the patient is only having once.
    ///
    /// So the clock is corrected and the date is left alone. The two only
    /// disagree for a visit registered before the UTC day has rolled over,
    /// and there the two boards agreeing with each other about one patient is
    /// worth more than either agreeing with the wall calendar.
    ///
    /// A visit built from a booking is stamped locally rather than in UTC, but
    /// one of those always has the booking it came from, so it is answered
    /// before this is reached.
    /// </summary>
    private static DateTime ClinicTimeOf(Visit visit) =>
        visit.VisitDate.Date
      + DateTime.SpecifyKind(visit.VisitDate, DateTimeKind.Utc).ToLocalTime().TimeOfDay;

    /// <summary>
    /// Where a booking stands, read off the study behind it. One still waiting
    /// is a patient expected; one being done or already read is a patient who
    /// is here; a released one is work that is over. Only ever applied to a
    /// booking this class raises itself — one somebody made is theirs to move.
    /// </summary>
    private static string BookingStatusFor(LabOrder order) => order.Status switch
    {
        LabStages.Collected or LabStages.Resulted => "InProgress",
        LabStages.Released => "Completed",
        _ => "Scheduled"
    };

    /// <summary>
    /// The next free booking code for a day, in the scheme the calendar uses.
    /// Counts the bookings already on the context as well as those on file, so
    /// registering two patients for the same procedure in one batch does not
    /// hand them both the same code.
    /// </summary>
    private async Task<string> NextCodeAsync(DateTime day)
    {
        var next = day.AddDays(1);

        var onFile = await _db.Appointments
            .CountAsync(a => a.ScheduledAt >= day && a.ScheduledAt < next);

        var pending = _db.ChangeTracker.Entries<Appointment>()
            .Count(e => e.State == EntityState.Added
                     && e.Entity.ScheduledAt >= day && e.Entity.ScheduledAt < next);

        return $"APT-{day:yyyyMMdd}-{onFile + pending + 1:D4}";
    }

    /// <summary>
    /// Puts the procedures already ordered at the desk onto the calendar, and
    /// answers how many bookings were new.
    ///
    /// <see cref="EnsureBookingAsync"/> only fires as a study is ordered, so
    /// every procedure registered before the desk was joined to the calendar
    /// sits on the Diagnostics board and nowhere else. One pass gives those
    /// the booking they should have had, each in the state its study is in.
    ///
    /// Idempotent, so every later start is a no-op. Each study is committed on
    /// its own, so one that cannot be booked costs only itself rather than
    /// abandoning the rest of the backlog.
    /// </summary>
    public async Task<int> BackfillBookingsAsync()
    {
        var procedures = ProcedureServices.Names.ToList();

        var orders = await _db.LabOrders
            .Include(o => o.LabTest)
            .Include(o => o.Visit)
            .Where(o => procedures.Contains(o.LabTest.Name))
            .OrderBy(o => o.Visit.VisitDate)
            .ToListAsync();

        var raised = 0;

        foreach (var order in orders)
        {
            var appointment = await EnsureBookingAsync(order);

            // EnsureBookingAsync answers the booking either way. Only one it
            // has just put on the context is new; the rest were already there.
            if (appointment is not null && _db.Entry(appointment).State == EntityState.Added)
                raised++;

            await _db.SaveChangesAsync();
        }

        return raised;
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
