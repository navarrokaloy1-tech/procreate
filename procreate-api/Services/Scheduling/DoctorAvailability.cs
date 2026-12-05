using ProCreateApi.Data;
using ProCreateApi.Models;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Services.Scheduling;

/// <summary>Why a block could not be saved, or null when it can.</summary>
public record BlockRefusal(string Message, bool IsConflict);

/// <summary>
/// When a doctor is not available, beyond their weekly hours.
///
/// A doctor is blocked out either for a whole date - leave, a conference -
/// or for a window of one, the way an out-of-office entry works in a mail
/// calendar: a hospital round from nine to eleven leaves the afternoon
/// bookable. Both live in the same rows (<see cref="DoctorDayOff"/>), so the
/// full-day feature is unchanged and a part-day is simply one with times on it.
///
/// Shared rather than sitting in a controller: the front desk books through
/// the appointments endpoint and a patient through the portal, and the two
/// must agree on when a doctor is away.
/// </summary>
public class DoctorAvailability
{
    private readonly AppDbContext _db;

    public DoctorAvailability(AppDbContext db) => _db = db;

    /// <summary>Every block on one date for one doctor, earliest first.</summary>
    public async Task<List<DoctorDayOff>> BlocksOnAsync(int doctorId, DateTime date)
    {
        var day = date.Date;
        var blocks = await _db.DoctorDaysOff
            .Where(d => d.DoctorId == doctorId && d.Date == day)
            .ToListAsync();

        return blocks
            .OrderByDescending(b => b.IsAllDay)
            .ThenBy(b => b.StartTime, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The block that covers this exact moment, or null when the doctor is
    /// free. A whole-day block covers every time on its date.
    /// </summary>
    public async Task<DoctorDayOff?> BlockCovering(int doctorId, DateTime moment)
    {
        var time = moment.ToString("HH:mm");
        var blocks = await BlocksOnAsync(doctorId, moment.Date);
        return blocks.FirstOrDefault(b => b.Covers(time));
    }

    /// <summary>
    /// A refusal naming the block, for the booking screens, or null when the
    /// moment is free.
    /// </summary>
    public async Task<string?> BookingRefusalAsync(Doctor doctor, DateTime moment)
    {
        var block = await BlockCovering(doctor.Id, moment);
        if (block is null) return null;

        var when = block.IsAllDay
            ? $"on {moment:MMMM d}"
            : $"from {ClockTime.Display(block.StartTime)} to {ClockTime.Display(block.EndTime)} on {moment:MMMM d}";

        return block.Reason.Length > 0
            ? $"Dr. {doctor.LastName} is away {when} ({block.Reason})."
            : $"Dr. {doctor.LastName} is away {when}.";
    }

    /// <summary>
    /// Checks a block somebody is about to save. <paramref name="excludeId"/>
    /// leaves the row being edited out of the overlap test, so saving a block
    /// unchanged is not a clash with itself.
    /// </summary>
    public async Task<BlockRefusal?> ValidateAsync(
        int doctorId, DateTime date, bool isAllDay,
        string startTime, string endTime, int? excludeId = null)
    {
        if (date.Date == default)
            return new BlockRefusal("A date is required.", false);

        if (!isAllDay)
        {
            if (startTime.Length == 0 || endTime.Length == 0)
                return new BlockRefusal(
                    "A start and end time are required unless the block is for the whole day.", false);

            if (string.CompareOrdinal(endTime, startTime) <= 0)
                return new BlockRefusal("The end time has to be later than the start time.", false);
        }

        var existing = await BlocksOnAsync(doctorId, date);
        var clash = existing.FirstOrDefault(b =>
            b.Id != excludeId && b.Overlaps(isAllDay, startTime, endTime));

        if (clash is not null)
        {
            return new BlockRefusal(
                clash.IsAllDay
                    ? $"That date is already blocked out for this doctor, all day."
                    : $"That overlaps a block already set for {clash.Window()} on this date.",
                true);
        }

        return null;
    }

    /// <summary>
    /// Appointments that would fall inside a proposed block.
    ///
    /// Nothing is cancelled here, and nothing is moved: the desk is told what
    /// is in the way and decides, because an appointment is an arrangement
    /// with a patient and this system does not get to break one on its own.
    /// </summary>
    public async Task<List<Appointment>> ConflictingAppointmentsAsync(
        int doctorId, DateTime date, bool isAllDay, string startTime, string endTime)
    {
        var day = date.Date;
        var next = day.AddDays(1);

        var sameDay = await _db.Appointments
            .Include(a => a.Patient)
            .Where(a => a.DoctorId == doctorId
                        && a.ScheduledAt >= day && a.ScheduledAt < next
                        && !a.IsArchived
                        && a.Status != "Cancelled" && a.Status != "NoShow")
            .OrderBy(a => a.ScheduledAt)
            .ToListAsync();

        if (isAllDay) return sameDay;

        return sameDay
            .Where(a =>
            {
                var time = a.ScheduledAt.ToString("HH:mm");
                return string.CompareOrdinal(time, startTime) >= 0
                    && string.CompareOrdinal(time, endTime) < 0;
            })
            .ToList();
    }
}
