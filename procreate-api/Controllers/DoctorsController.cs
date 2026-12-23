using ProCreateApi.Data;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Auth;
using ProCreateApi.Services.Scheduling;
using ProCreateApi.Services.Search;
using ProCreateApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DoctorsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly DoctorAvailability _availability;
    private readonly AuditTrail _audit;

    public DoctorsController(AppDbContext db, DoctorAvailability availability, AuditTrail audit)
    {
        _db = db;
        _availability = availability;
        _audit = audit;
    }

    public record DoctorListDto(
        int Id, string DoctorCode, string FullName, string Specialty, string SubSpecialty,
        string Affiliation, int ReferralCount,
        string Email, string ContactNumber, string PrcLicenseNumber,
        decimal ConsultationFee, bool IsActive, bool HasLogin);

    public record ScheduleDto(int DayOfWeek, bool IsAvailable, string StartTime, string EndTime);

    /// <summary>
    /// One blocked period. <paramref name="IsAllDay"/> true means the whole
    /// date, which is what every day off meant before part-days existed, and
    /// is what rows written back then still report. Otherwise the window runs
    /// from <paramref name="StartTime"/> to <paramref name="EndTime"/>,
    /// wall-clock "HH:mm" in clinic time, as the weekly schedule stores them.
    /// </summary>
    public record DayOffDto(
        int Id, DateTime Date, string Reason,
        bool IsAllDay, string StartTime, string EndTime, string Window);

    public record DayOffRequest(
        DateTime Date, string? Reason, bool IsAllDay = true,
        string? StartTime = null, string? EndTime = null);

    /// <summary>An appointment already booked inside a block somebody is setting.</summary>
    public record DayOffConflictDto(
        int Id, string AppointmentCode, DateTime ScheduledAt, string PatientName, string Status);

    private static DayOffDto ToDto(DoctorDayOff d) =>
        new(d.Id, d.Date, d.Reason, d.IsAllDay, d.StartTime, d.EndTime, d.Window());

    public record DoctorDetailDto(
        int Id, string DoctorCode, string FirstName, string MiddleName, string LastName,
        string Suffix, string Gender, string Specialty, string SubSpecialty, string Affiliation,
        string Email, string ContactNumber, string PrcLicenseNumber, DateTime? PrcLicenseExpiry,
        string PtrNumber, string S2LicenseNumber, string TinNumber,
        decimal ConsultationFee, decimal FollowUpFee, decimal SpecialistFee,
        string Bio, bool IsActive, int? UserId, bool HasSignature, int ReferralCount,
        List<ScheduleDto> Schedules);

    public record DoctorWriteRequest(
        string FirstName, string MiddleName, string LastName, string Suffix, string Gender,
        string Specialty, string SubSpecialty, string Affiliation, string Email, string ContactNumber,
        string PrcLicenseNumber, DateTime? PrcLicenseExpiry, string PtrNumber,
        string S2LicenseNumber, string TinNumber, decimal ConsultationFee,
        decimal FollowUpFee, decimal SpecialistFee, string Bio, bool IsActive, int? UserId);

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? search, [FromQuery] string? specialty, [FromQuery] bool? isActive,
        [FromQuery] string? affiliation,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 15)
    {
        var query = _db.Doctors.AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            foreach (var token in SearchTerms.Tokenize(search))
            {
                var term = SearchTerms.Pattern(token);
                query = query.Where(d =>
                    EF.Functions.Like(d.FirstName.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.LastName.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.DoctorCode.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.PrcLicenseNumber.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.Specialty.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.Email.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(d.ContactNumber.ToLower(), term, SearchTerms.Escape));
            }
        }

        if (!string.IsNullOrWhiteSpace(specialty))
            query = query.Where(d => d.Specialty == specialty);

        if (isActive.HasValue)
            query = query.Where(d => d.IsActive == isActive.Value);

        // "In-House" or "Outside". The appointment calendars ask for in-house
        // only: an outside doctor is somebody who refers patients here, not
        // somebody who holds clinics, so they have no place in a day's filter
        // or in the list you book against.
        if (!string.IsNullOrWhiteSpace(affiliation))
            query = query.Where(d => d.Affiliation == affiliation);

        var total = await query.CountAsync();

        var doctors = await query
            // In-house doctors sort to the top, outside below, each alphabetical.
            .OrderBy(d => d.Affiliation == "In-House" ? 0 : 1)
            .ThenBy(d => d.LastName).ThenBy(d => d.FirstName)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DoctorListDto(
                d.Id, d.DoctorCode,
                ("Dr. " + d.FirstName + " " + d.LastName).Trim(),
                d.Specialty, d.SubSpecialty, d.Affiliation,
                _db.Visits.Count(v => v.ReferringDoctorId == d.Id),
                d.Email, d.ContactNumber,
                d.PrcLicenseNumber, d.ConsultationFee, d.IsActive, d.UserId != null))
            .ToListAsync();

        return Ok(new { total, page, pageSize, data = doctors });
    }

    // ----------------------------------------------------------
    // Days a doctor is not here
    // ----------------------------------------------------------

    /// <summary>
    /// The dates this doctor is blocked out for, from today forward.
    ///
    /// Past days off are left out: they are history, and a list of them
    /// would bury the ones that still stop a booking.
    /// </summary>
    [HttpGet("{id:int}/days-off")]
    public async Task<IActionResult> GetDaysOff(int id, [FromQuery] bool includePast = false)
    {
        if (!await _db.Doctors.AnyAsync(d => d.Id == id))
            return NotFound(new { message = "Doctor not found." });

        var from = DateTime.Today;
        var query = _db.DoctorDaysOff.Where(d => d.DoctorId == id);
        if (!includePast) query = query.Where(d => d.Date >= from);

        var rows = await query.ToListAsync();

        // Whole-day blocks lead each date, then the windows in clock order.
        var days = rows
            .OrderBy(d => d.Date)
            .ThenByDescending(d => d.IsAllDay)
            .ThenBy(d => d.StartTime, StringComparer.Ordinal)
            .Select(ToDto)
            .ToList();

        return Ok(new { total = days.Count, data = days });
    }

    /// <summary>
    /// Blocks a doctor out - for a whole date, or for a window of one.
    ///
    /// A part-day block leaves the rest of the date bookable, and several can
    /// sit on the same date as long as they do not overlap. Appointments
    /// already booked inside the window are reported back rather than touched:
    /// an appointment is an arrangement with a patient, and this system does
    /// not cancel one on somebody's behalf. Pass <c>force=true</c> once the
    /// desk has seen the list and still wants the block.
    /// </summary>
    [HttpPost("{id:int}/days-off")]
    public async Task<IActionResult> AddDayOff(
        int id, [FromBody] DayOffRequest request, [FromQuery] bool force = false)
    {
        if (!await _db.Doctors.AnyAsync(d => d.Id == id))
            return NotFound(new { message = "Doctor not found." });

        var date = request.Date.Date;
        var isAllDay = request.IsAllDay;
        var start = isAllDay ? string.Empty : ClockTime.Normalise(request.StartTime);
        var end = isAllDay ? string.Empty : ClockTime.Normalise(request.EndTime);

        var refusal = await _availability.ValidateAsync(id, date, isAllDay, start, end);
        if (refusal is not null)
            return refusal.IsConflict
                ? Conflict(new { message = refusal.Message })
                : BadRequest(new { message = refusal.Message });

        var conflicts = await _availability
            .ConflictingAppointmentsAsync(id, date, isAllDay, start, end);

        if (conflicts.Count > 0 && !force)
            return Conflict(new
            {
                message = conflicts.Count == 1
                    ? "One appointment is already booked in that period. Move or cancel it, or confirm to block the time anyway."
                    : $"{conflicts.Count} appointments are already booked in that period. Move or cancel them, or confirm to block the time anyway.",
                requiresConfirmation = true,
                conflicts = conflicts.Select(ToConflictDto).ToList()
            });

        var dayOff = new DoctorDayOff
        {
            DoctorId = id,
            Date = date,
            Reason = request.Reason?.Trim() ?? string.Empty,
            IsAllDay = isAllDay,
            StartTime = start,
            EndTime = end,
        };

        _db.DoctorDaysOff.Add(dayOff);
        await _db.SaveChangesAsync();

        _audit.Record(User, AuditEntities.DoctorDayOff, dayOff.Id, AuditActions.Created,
            $"Doctor {id} blocked out on {date:yyyy-MM-dd} ({dayOff.Window()}).");
        await _db.SaveChangesAsync();

        return Ok(new
        {
            dayOff = ToDto(dayOff),
            conflicts = conflicts.Select(ToConflictDto).ToList()
        });
    }

    /// <summary>Changes a blocked period - its date, its window, or its reason.</summary>
    [HttpPut("{id:int}/days-off/{dayOffId:int}")]
    public async Task<IActionResult> UpdateDayOff(
        int id, int dayOffId, [FromBody] DayOffRequest request, [FromQuery] bool force = false)
    {
        var dayOff = await _db.DoctorDaysOff
            .FirstOrDefaultAsync(d => d.Id == dayOffId && d.DoctorId == id);

        if (dayOff is null) return NotFound(new { message = "That blocked period no longer exists." });

        var date = request.Date.Date;
        var isAllDay = request.IsAllDay;
        var start = isAllDay ? string.Empty : ClockTime.Normalise(request.StartTime);
        var end = isAllDay ? string.Empty : ClockTime.Normalise(request.EndTime);

        var refusal = await _availability.ValidateAsync(id, date, isAllDay, start, end, dayOff.Id);
        if (refusal is not null)
            return refusal.IsConflict
                ? Conflict(new { message = refusal.Message })
                : BadRequest(new { message = refusal.Message });

        var conflicts = await _availability
            .ConflictingAppointmentsAsync(id, date, isAllDay, start, end);

        if (conflicts.Count > 0 && !force)
            return Conflict(new
            {
                message = conflicts.Count == 1
                    ? "One appointment is already booked in that period. Move or cancel it, or confirm to block the time anyway."
                    : $"{conflicts.Count} appointments are already booked in that period. Move or cancel them, or confirm to block the time anyway.",
                requiresConfirmation = true,
                conflicts = conflicts.Select(ToConflictDto).ToList()
            });

        dayOff.Date = date;
        dayOff.IsAllDay = isAllDay;
        dayOff.StartTime = start;
        dayOff.EndTime = end;
        dayOff.Reason = request.Reason?.Trim() ?? string.Empty;

        _audit.Record(User, AuditEntities.DoctorDayOff, dayOff.Id, AuditActions.Updated,
            $"Doctor {id} blocked period changed to {date:yyyy-MM-dd} ({dayOff.Window()}).");

        await _db.SaveChangesAsync();

        return Ok(new
        {
            dayOff = ToDto(dayOff),
            conflicts = conflicts.Select(ToConflictDto).ToList()
        });
    }

    [HttpDelete("{id:int}/days-off/{dayOffId:int}")]
    public async Task<IActionResult> RemoveDayOff(int id, int dayOffId)
    {
        var dayOff = await _db.DoctorDaysOff
            .FirstOrDefaultAsync(d => d.Id == dayOffId && d.DoctorId == id);

        if (dayOff is null) return NotFound();

        _audit.Record(User, AuditEntities.DoctorDayOff, dayOff.Id, AuditActions.Deleted,
            $"Doctor {id} block on {dayOff.Date:yyyy-MM-dd} ({dayOff.Window()}) removed.");

        _db.DoctorDaysOff.Remove(dayOff);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private static DayOffConflictDto ToConflictDto(Appointment a) =>
        new(a.Id, a.AppointmentCode, a.ScheduledAt,
            a.Patient is null ? string.Empty : PatientNames.Listing(a.Patient),
            a.Status);

    /// <summary>Distinct specialties present in the data, for the filter dropdown.</summary>
    [HttpGet("specialties")]
    public async Task<IActionResult> GetSpecialties()
    {
        var specialties = await _db.Doctors
            .Where(d => d.Specialty != "")
            .Select(d => d.Specialty)
            .Distinct().OrderBy(s => s)
            .ToListAsync();

        return Ok(specialties);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var doctor = await _db.Doctors
            .Include(d => d.Schedules)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (doctor is null) return NotFound();

        return Ok(ToDetail(doctor, await _db.Visits.CountAsync(v => v.ReferringDoctorId == doctor.Id)));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] DoctorWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName))
            return BadRequest(new { message = "First and last name are required." });

        if (string.IsNullOrWhiteSpace(request.Specialty))
            return BadRequest(new { message = "Specialty is required." });

        var doctor = new Doctor { DoctorCode = await NextDoctorCodeAsync() };
        Apply(doctor, request);

        // Every doctor gets a full week of schedule rows so the Schedule tab
        // always has something to edit.
        doctor.Schedules = Enumerable.Range(0, 7)
            .Select(day => new DoctorSchedule
            {
                DayOfWeek = day,
                IsAvailable = day >= 1 && day <= 5,
                StartTime = "08:00",
                EndTime = "17:00"
            }).ToList();

        _db.Doctors.Add(doctor);
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetById), new { id = doctor.Id }, ToDetail(doctor));
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] DoctorWriteRequest request)
    {
        var doctor = await _db.Doctors
            .Include(d => d.Schedules)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (doctor is null) return NotFound();

        Apply(doctor, request);
        await _db.SaveChangesAsync();

        return Ok(ToDetail(doctor, await _db.Visits.CountAsync(v => v.ReferringDoctorId == doctor.Id)));
    }

    /// <summary>Replace a doctor's weekly availability in one call.</summary>
    [HttpPut("{id}/schedule")]
    public async Task<IActionResult> UpdateSchedule(int id, [FromBody] List<ScheduleDto> schedule)
    {
        var doctor = await _db.Doctors
            .Include(d => d.Schedules)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (doctor is null) return NotFound();

        foreach (var incoming in schedule)
        {
            if (incoming.DayOfWeek is < 0 or > 6)
                return BadRequest(new { message = "DayOfWeek must be 0 (Sunday) through 6 (Saturday)." });

            var row = doctor.Schedules.FirstOrDefault(s => s.DayOfWeek == incoming.DayOfWeek);
            if (row is null)
            {
                doctor.Schedules.Add(new DoctorSchedule
                {
                    DayOfWeek = incoming.DayOfWeek,
                    IsAvailable = incoming.IsAvailable,
                    StartTime = incoming.StartTime,
                    EndTime = incoming.EndTime
                });
            }
            else
            {
                row.IsAvailable = incoming.IsAvailable;
                row.StartTime = incoming.StartTime;
                row.EndTime = incoming.EndTime;
            }
        }

        await _db.SaveChangesAsync();
        return Ok(ToDetail(doctor, await _db.Visits.CountAsync(v => v.ReferringDoctorId == doctor.Id)));
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var doctor = await _db.Doctors.FindAsync(id);
        if (doctor is null) return NotFound();

        // Appointments reference doctors with Restrict, so deactivate rather than
        // orphan a booking history.
        var hasAppointments = await _db.Appointments.AnyAsync(a => a.DoctorId == id);
        if (hasAppointments)
        {
            doctor.IsActive = false;
            await _db.SaveChangesAsync();
            return Ok(new { message = "Doctor has appointment history and was deactivated instead of deleted." });
        }

        _db.Doctors.Remove(doctor);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private static void Apply(Doctor doctor, DoctorWriteRequest r)
    {
        doctor.FirstName = r.FirstName?.Trim() ?? "";
        doctor.MiddleName = r.MiddleName?.Trim() ?? "";
        doctor.LastName = r.LastName?.Trim() ?? "";
        doctor.Suffix = r.Suffix?.Trim() ?? "";
        doctor.Gender = r.Gender ?? "";
        doctor.Specialty = r.Specialty?.Trim() ?? "";
        doctor.SubSpecialty = r.SubSpecialty?.Trim() ?? "";
        doctor.Affiliation = r.Affiliation == "Outside" ? "Outside" : "In-House";
        doctor.Email = r.Email?.Trim() ?? "";
        doctor.ContactNumber = r.ContactNumber?.Trim() ?? "";
        doctor.PrcLicenseNumber = r.PrcLicenseNumber?.Trim() ?? "";
        doctor.PrcLicenseExpiry = r.PrcLicenseExpiry;
        doctor.PtrNumber = r.PtrNumber?.Trim() ?? "";
        doctor.S2LicenseNumber = r.S2LicenseNumber?.Trim() ?? "";
        doctor.TinNumber = r.TinNumber?.Trim() ?? "";
        doctor.ConsultationFee = r.ConsultationFee;
        doctor.FollowUpFee = r.FollowUpFee;
        doctor.SpecialistFee = r.SpecialistFee;
        doctor.Bio = r.Bio?.Trim() ?? "";
        doctor.IsActive = r.IsActive;
        doctor.UserId = r.UserId;
    }

    private static DoctorDetailDto ToDetail(Doctor d, int referralCount = 0) => new(
        d.Id, d.DoctorCode, d.FirstName, d.MiddleName, d.LastName, d.Suffix, d.Gender,
        d.Specialty, d.SubSpecialty, d.Affiliation, d.Email, d.ContactNumber, d.PrcLicenseNumber,
        d.PrcLicenseExpiry, d.PtrNumber, d.S2LicenseNumber, d.TinNumber,
        d.ConsultationFee, d.FollowUpFee, d.SpecialistFee, d.Bio, d.IsActive, d.UserId,
        d.SignatureImage != null && d.SignatureImage.Length > 0, referralCount,
        d.Schedules.OrderBy(s => s.DayOfWeek)
            .Select(s => new ScheduleDto(s.DayOfWeek, s.IsAvailable, s.StartTime, s.EndTime))
            .ToList());

    // ----------------------------------------------------------
    // Signature
    // ----------------------------------------------------------

    /// <summary>Two megabytes is generous for a signature and stops a scan of
    /// a whole page being stored in a row.</summary>
    private const int MaxSignatureBytes = 2 * 1024 * 1024;

    private static readonly string[] SignatureTypes =
    {
        "image/png", "image/jpeg", "image/jpg", "image/webp", "image/gif"
    };

    /// <summary>
    /// Stores the doctor's signature. It is stamped on results and
    /// certificates issued in their name, so only an image is accepted — a PDF
    /// or a document would not render where those are drawn.
    /// </summary>
    [HttpPost("{id}/signature")]
    [RequestSizeLimit(MaxSignatureBytes + 1024 * 64)]
    public async Task<IActionResult> UploadSignature(int id, [FromForm] IFormFile? file)
    {
        var doctor = await _db.Doctors.FindAsync(id);
        if (doctor is null) return NotFound(new { message = "Doctor not found." });

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Choose a signature image to upload." });

        if (file.Length > MaxSignatureBytes)
            return BadRequest(new { message = "The signature must be under 2 MB." });

        var contentType = (file.ContentType ?? string.Empty).ToLowerInvariant();
        if (!SignatureTypes.Contains(contentType))
            return BadRequest(new { message = "The signature must be a PNG, JPEG, WebP or GIF image." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);

        doctor.SignatureImage = buffer.ToArray();
        doctor.SignatureContentType = contentType;
        doctor.SignatureFileName = Path.GetFileName(file.FileName);
        doctor.SignatureUploadedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();

        return Ok(new
        {
            message = "Signature saved.",
            doctor.SignatureFileName,
            sizeBytes = doctor.SignatureImage.Length,
            uploadedAt = doctor.SignatureUploadedAt
        });
    }

    /// <summary>
    /// The stored image. Served rather than inlined so the forms and print
    /// sheets can simply point an img at it.
    /// </summary>
    [HttpGet("{id}/signature")]
    public async Task<IActionResult> GetSignature(int id)
    {
        var doctor = await _db.Doctors
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id);

        if (doctor?.SignatureImage is null || doctor.SignatureImage.Length == 0)
            return NotFound();

        return File(doctor.SignatureImage, doctor.SignatureContentType);
    }

    [HttpDelete("{id}/signature")]
    public async Task<IActionResult> DeleteSignature(int id)
    {
        var doctor = await _db.Doctors.FindAsync(id);
        if (doctor is null) return NotFound(new { message = "Doctor not found." });

        doctor.SignatureImage = null;
        doctor.SignatureContentType = string.Empty;
        doctor.SignatureFileName = string.Empty;
        doctor.SignatureUploadedAt = null;

        await _db.SaveChangesAsync();
        return Ok(new { message = "Signature removed." });
    }

    private async Task<string> NextDoctorCodeAsync()
    {
        var count = await _db.Doctors.CountAsync();
        return $"DR-{count + 1:D4}";
    }
}
