using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Appointments;
using ProCreateApi.Services.Scheduling;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AppointmentsController : ControllerBase
{
    private readonly AppDbContext _db;

    private readonly BatchBooking _booking;
    private readonly DoctorAvailability _availability;
    private readonly ProcedureOrdering _procedures;

    public AppointmentsController(
        AppDbContext db, BatchBooking booking, DoctorAvailability availability,
        ProcedureOrdering procedures)
    {
        _db = db;
        _booking = booking;
        _availability = availability;
        _procedures = procedures;
    }

    /// <summary>Statuses shown in the calendar legend, in workflow order.</summary>
    private static readonly string[] Statuses =
    {
        "Scheduled", "Confirmed", "CheckedIn", "InProgress",
        "Completed", "Pending", "Cancelled", "NoShow"
    };

    public record AppointmentDto(
        int Id, string AppointmentCode, int PatientId, string PatientName, string PatientCode,
        int DoctorId, string DoctorName, string Service, DateTime ScheduledAt,
        string Type, string Status, string ChiefComplaint, string Notes, bool IsArchived,
        int? BatchId, int QueuePosition,
        /// <summary>Where this patient has got to while they wait.</summary>
        string WaitingNote);

    /// <summary>
    /// <paramref name="BatchId"/> books into a named session block, which sets
    /// the time from the block and puts the patient at the back of its queue —
    /// how the patient portal books. Left null, as the front desk's calendar
    /// sends it, <paramref name="ScheduledAt"/> stands and the block it falls
    /// in is worked out from it, so a consultation is always on the board.
    /// </summary>
    public record AppointmentWriteRequest(
        int PatientId, int DoctorId, string Service, DateTime ScheduledAt,
        string Type, string Status, string ChiefComplaint, string Notes, int? BatchId);

    /// <summary>
    /// Appointments in a window. Pass `from`/`to` for a calendar month, or
    /// `date` for a single day. `doctorId` scopes the list to one practitioner.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] DateTime? date,
        [FromQuery] int? doctorId, [FromQuery] string? status, [FromQuery] bool includeArchived = false)
    {
        var query = _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .AsQueryable();

        if (date.HasValue)
        {
            var day = date.Value.Date;
            query = query.Where(a => a.ScheduledAt >= day && a.ScheduledAt < day.AddDays(1));
        }
        else
        {
            if (from.HasValue) query = query.Where(a => a.ScheduledAt >= from.Value.Date);
            if (to.HasValue) query = query.Where(a => a.ScheduledAt < to.Value.Date.AddDays(1));
        }

        if (doctorId.HasValue) query = query.Where(a => a.DoctorId == doctorId.Value);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(a => a.Status == status);
        if (!includeArchived) query = query.Where(a => !a.IsArchived);

        var appointments = await query
            .OrderBy(a => a.ScheduledAt)
            .Select(a => Project(a))
            .ToListAsync();

        return Ok(new { total = appointments.Count, data = appointments });
    }

    /// <summary>Counts by status for the given day — drives the legend badges.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] DateTime? date, [FromQuery] int? doctorId)
    {
        var day = (date ?? DateTime.Today).Date;

        var query = _db.Appointments
            .Where(a => !a.IsArchived && a.ScheduledAt >= day && a.ScheduledAt < day.AddDays(1));

        if (doctorId.HasValue) query = query.Where(a => a.DoctorId == doctorId.Value);

        var grouped = await query
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        return Ok(new
        {
            date = day,
            total = grouped.Sum(g => g.Count),
            byStatus = Statuses.ToDictionary(
                s => s,
                s => grouped.FirstOrDefault(g => g.Status == s)?.Count ?? 0)
        });
    }

    [HttpGet("statuses")]
    public IActionResult GetStatuses() => Ok(Statuses);

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var appointment = await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Where(a => a.Id == id)
            .Select(a => Project(a))
            .FirstOrDefaultAsync();

        return appointment is null ? NotFound() : Ok(appointment);
    }

    [HttpPost]
    [Authorize(Roles = Roles.Schedulers)]
    public async Task<IActionResult> Create([FromBody] AppointmentWriteRequest request)
    {
        var service = string.IsNullOrWhiteSpace(request.Service)
            ? "General Consultation"
            : request.Service.Trim();

        var (batch, batchError) = await ResolveBatchAsync(
            request.BatchId, request.PatientId, service, request.ScheduledAt, null);
        if (batchError is not null) return batchError;

        var scheduledAt = ScheduledAtFor(request, batch);

        var validation = await ValidateAsync(request with { ScheduledAt = scheduledAt }, service, batch is not null);
        if (validation is not null) return validation;

        var appointment = new Appointment
        {
            AppointmentCode = await NextCodeAsync(scheduledAt),
            PatientId = request.PatientId,
            DoctorId = request.DoctorId,
            Service = service,
            ScheduledAt = scheduledAt,
            Type = string.IsNullOrWhiteSpace(request.Type) ? "Scheduled" : request.Type,
            Status = string.IsNullOrWhiteSpace(request.Status) ? "Scheduled" : request.Status,
            ChiefComplaint = request.ChiefComplaint?.Trim() ?? "",
            Notes = request.Notes?.Trim() ?? "",
            BatchId = batch?.Id,
            // Back of the queue: booking order is the default order of service.
            QueuePosition = batch is null ? 0 : NextPosition(batch)
        };

        _db.Appointments.Add(appointment);
        await _db.SaveChangesAsync();

        // Booking a procedure puts the study on the diagnostic board straight
        // away, so the department sees what its day holds instead of finding
        // out when the patient walks in. Raised as Booked, so it is on the
        // board without being on anybody's bill. Saved after the appointment
        // because the study's barcode quotes its id.
        await _procedures.EnsureOrderAsync(appointment);
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetById), new { id = appointment.Id }, await ReloadAsync(appointment.Id));
    }

    [HttpPut("{id}")]
    [Authorize(Roles = Roles.Schedulers)]
    public async Task<IActionResult> Update(int id, [FromBody] AppointmentWriteRequest request)
    {
        var appointment = await _db.Appointments.FindAsync(id);
        if (appointment is null) return NotFound();

        var service = string.IsNullOrWhiteSpace(request.Service)
            ? appointment.Service
            : request.Service.Trim();

        var (batch, batchError) = await ResolveBatchAsync(
            request.BatchId, request.PatientId, service, request.ScheduledAt, id);
        if (batchError is not null) return batchError;

        var scheduledAt = ScheduledAtFor(request, batch);

        var validation = await ValidateAsync(request with { ScheduledAt = scheduledAt }, service, batch is not null, id);
        if (validation is not null) return validation;

        // Moving into a different block puts the patient at the back of it; the
        // front desk reorders from the board rather than from this form.
        if (batch is not null && appointment.BatchId != batch.Id)
            appointment.QueuePosition = NextPosition(batch);

        appointment.BatchId = batch?.Id;
        if (batch is null) appointment.QueuePosition = 0;

        appointment.PatientId = request.PatientId;
        appointment.DoctorId = request.DoctorId;
        appointment.Service = service;
        appointment.ScheduledAt = scheduledAt;
        appointment.Type = request.Type ?? appointment.Type;
        appointment.Status = request.Status ?? appointment.Status;
        appointment.ChiefComplaint = request.ChiefComplaint?.Trim() ?? "";
        appointment.Notes = request.Notes?.Trim() ?? "";

        // The edit form can move an appointment to CheckedIn too, and it can
        // switch a consultation to a procedure. Either way the patient is
        // here for a study, so raise it from this path as well - otherwise
        // whether the scan reaches the Diagnostics board depends on which
        // screen the clerk happened to use.
        await _procedures.EnsureOrderAsync(appointment);

        await _db.SaveChangesAsync();
        return Ok(await ReloadAsync(id));
    }

    [HttpPatch("{id}/status")]
    [Authorize(Roles = Roles.Schedulers)]
    public async Task<IActionResult> UpdateStatus(int id, [FromBody] Dictionary<string, string> body)
    {
        if (!body.TryGetValue("status", out var status) || !Statuses.Contains(status))
            return BadRequest(new { message = $"Status must be one of: {string.Join(", ", Statuses)}." });

        var appointment = await _db.Appointments.FindAsync(id);
        if (appointment is null) return NotFound();

        appointment.Status = status;

        // Moving a booking along moves its study with it: arriving turns a
        // booked scan into an order the department works through and the
        // cashier can charge for, and calling the appointment off cancels a
        // scan that had not started. Idempotent, so going from CheckedIn to
        // InProgress does not order the scan a second time.
        await _procedures.EnsureOrderAsync(appointment);

        await _db.SaveChangesAsync();
        return Ok(await ReloadAsync(id));
    }

    /// <summary>Archive rather than delete, so history stays auditable.</summary>
    [HttpPatch("{id}/archive")]
    [Authorize(Roles = Roles.Schedulers)]
    public async Task<IActionResult> Archive(int id, [FromBody] Dictionary<string, bool> body)
    {
        var appointment = await _db.Appointments.FindAsync(id);
        if (appointment is null) return NotFound();

        appointment.IsArchived = body.TryGetValue("isArchived", out var archived) ? archived : true;
        await _db.SaveChangesAsync();
        return Ok(await ReloadAsync(id));
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = Roles.Schedulers)]
    public async Task<IActionResult> Delete(int id)
    {
        var appointment = await _db.Appointments.FindAsync(id);
        if (appointment is null) return NotFound();

        _db.Appointments.Remove(appointment);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Resolves the session block this booking belongs in.
    ///
    /// Asked for one by id, the block has to have room — that refusal is the
    /// point of choosing a block by hand. Asked for nothing, the time decides:
    /// a consultation goes into the block its time falls in, because the batch
    /// board is made of blocks and one left outside them is invisible there.
    /// The booking keeps its own time either way; only a block chosen by id
    /// overrides it, which is what the patient portal books under.
    ///
    /// Procedures are left alone. They are not run to the clock — the board
    /// gathers them onto a card per procedure instead of into blocks — so
    /// placing them by time would mean nothing.
    /// </summary>
    private async Task<(AppointmentBatch? Batch, IActionResult? Error)> ResolveBatchAsync(
        int? batchId, int patientId, string service, DateTime at, int? excludeAppointmentId)
    {
        if (batchId is null)
        {
            return AppointmentBatchesController.ProcedureServices.Contains(service)
                ? (null, null)
                : (await _booking.BlockForAsync(at), null);
        }

        var batch = await _booking.FindAsync(batchId.Value);

        if (batch is null)
            return (null, BadRequest(new { message = "Selected time block does not exist." }));

        // The same check the patient portal books under, so the two cannot
        // drift into disagreeing about what a full block is.
        var serviceDefaults = await _booking.ServiceDefaultsAsync();
        var refusal = BatchBooking.Check(batch, patientId, service, serviceDefaults, excludeAppointmentId);

        if (refusal is not null)
        {
            return (null, refusal.IsConflict
                ? Conflict(new { message = refusal.Message })
                : BadRequest(new { message = refusal.Message }));
        }

        return (batch, null);
    }

    /// <summary>
    /// A block asked for by id fixes the time to its start — that is what
    /// booking into a session means. A block the time itself picked leaves the
    /// time alone: it is the hour the desk agreed with the patient, and the
    /// block only decides where they stand in the day's queue.
    /// </summary>
    private static DateTime ScheduledAtFor(AppointmentWriteRequest request, AppointmentBatch? batch) =>
        request.BatchId is null || batch is null ? request.ScheduledAt : BatchBooking.StartsAt(batch);

    /// <summary>Next free place at the back of a block's queue.</summary>
    private static int NextPosition(AppointmentBatch batch) => BatchBooking.NextPosition(batch);

    /// <summary>
    /// Rejects unknown patients/doctors, out-of-hours slots, and double-booking
    /// the same practitioner at the same time.
    ///
    /// Procedures are the exception: they are run by the clinic rather than
    /// booked against a named practitioner — the Procedures sheet does not even
    /// offer a doctor — so none of the doctor's own rules (working days, hours,
    /// clashes) apply to them. Only that the doctor on the record exists is
    /// still checked, since the appointment has to point at one.
    /// </summary>
    private async Task<IActionResult?> ValidateAsync(
        AppointmentWriteRequest request, string service,
        bool batched = false, int? excludeAppointmentId = null)
    {
        if (request.ScheduledAt == default)
            return BadRequest(new { message = "A date and time is required." });

        if (!await _db.Patients.AnyAsync(p => p.Id == request.PatientId))
            return BadRequest(new { message = "Selected patient does not exist." });

        var doctor = await _db.Doctors
            .Include(d => d.Schedules)
            .FirstOrDefaultAsync(d => d.Id == request.DoctorId);

        if (doctor is null)
            return BadRequest(new { message = "Selected doctor does not exist." });

        // A clinic holiday shuts the building, so it stops a procedure as surely
        // as a consultation — checked before the procedure exemption below.
        var date = request.ScheduledAt.Date;
        var holiday = await _db.ClinicHolidays.FirstOrDefaultAsync(h => h.Date == date);

        if (holiday is not null)
        {
            return BadRequest(new
            {
                message = holiday.Name.Length > 0
                    ? $"The clinic is closed on {date:MMMM d} ({holiday.Name})."
                    : $"The clinic is closed on {date:MMMM d}."
            });
        }

        if (AppointmentBatchesController.ProcedureServices.Contains(service)) return null;

        if (!doctor.IsActive)
            return BadRequest(new { message = "Selected doctor is inactive." });

        // Leave, a conference, a hospital duty - set ahead of time against this
        // one date, and it overrides whatever the weekly schedule says. A block
        // can cover the whole date or a window of it, so the time is part of
        // the question; see DoctorAvailability, which the portal reads too.
        var away = await _availability.BookingRefusalAsync(doctor, request.ScheduledAt);
        if (away is not null) return BadRequest(new { message = away });

        var day = (int)request.ScheduledAt.DayOfWeek;
        var slot = doctor.Schedules.FirstOrDefault(s => s.DayOfWeek == day);

        if (slot is null || !slot.IsAvailable)
            return BadRequest(new { message = $"Dr. {doctor.LastName} is not available on {request.ScheduledAt.DayOfWeek}s." });

        var time = request.ScheduledAt.ToString("HH:mm");
        if (string.Compare(time, slot.StartTime, StringComparison.Ordinal) < 0 ||
            string.Compare(time, slot.EndTime, StringComparison.Ordinal) > 0)
        {
            return BadRequest(new
            {
                message = $"{time} is outside Dr. {doctor.LastName}'s hours ({slot.StartTime}–{slot.EndTime})."
            });
        }

        // Exact-time double booking only means something for an appointment
        // booked at an exact time. Everyone in a session block shares its start
        // time by design, so this check would reject all but the first of them;
        // capacity and the patient-already-in-this-block check cover those.
        if (batched) return null;

        var clash = await _db.Appointments.AnyAsync(a =>
            a.DoctorId == request.DoctorId &&
            a.ScheduledAt == request.ScheduledAt &&
            a.Id != excludeAppointmentId &&
            a.BatchId == null &&
            !a.IsArchived &&
            a.Status != "Cancelled" && a.Status != "NoShow");

        if (clash)
            return Conflict(new { message = "That doctor already has an appointment at this time." });

        return null;
    }

    private async Task<AppointmentDto?> ReloadAsync(int id) =>
        await _db.Appointments
            .Include(a => a.Patient)
            .Include(a => a.Doctor)
            .Where(a => a.Id == id)
            .Select(a => Project(a))
            .FirstOrDefaultAsync();

    /// <summary>Flat projection — keeps the Patient/Doctor graph out of the JSON.</summary>
    private static AppointmentDto Project(Appointment a) => new(
        a.Id, a.AppointmentCode, a.PatientId,
        (a.Patient.FirstName + " " + a.Patient.LastName).Trim(),
        a.Patient.PatientCode,
        a.DoctorId,
        ("Dr. " + a.Doctor.FirstName + " " + a.Doctor.LastName).Trim(),
        a.Service, a.ScheduledAt, a.Type, a.Status,
        a.ChiefComplaint, a.Notes, a.IsArchived,
        a.BatchId, a.QueuePosition, a.WaitingNote);

    private async Task<string> NextCodeAsync(DateTime scheduledAt)
    {
        var day = scheduledAt.Date;
        var sameDay = await _db.Appointments
            .CountAsync(a => a.ScheduledAt >= day && a.ScheduledAt < day.AddDays(1));

        return $"APT-{day:yyyyMMdd}-{sameDay + 1:D4}";
    }
}
