using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;

namespace ProCreateApi.Tests;

/// <summary>
/// Blocking a doctor out, by the whole date or by the hour.
///
/// The thing worth protecting here is that nothing in this feature touches an
/// appointment: a booking already in the window is reported back and left
/// exactly where it is, whatever the desk then decides.
/// </summary>
public class DoctorScheduleBlockTests : IDisposable
{
    private readonly TestClinic _clinic = new();
    private readonly DateTime _date = DateTime.Today.AddDays(7);

    public void Dispose() => _clinic.Dispose();

    private DoctorsController Desk() =>
        TestClinic.As(
            new DoctorsController(_clinic.Db, _clinic.Availability(), _clinic.Audit()),
            TestClinic.Account(3, "front.desk", Roles.Secretary));

    private static DoctorsController.DayOffRequest WholeDay(DateTime date, string reason = "") =>
        new(date, reason, true, null, null);

    private static DoctorsController.DayOffRequest Window(
        DateTime date, string start, string end, string reason = "") =>
        new(date, reason, false, start, end);

    private Appointment Book(Doctor doctor, Patient patient, DateTime at)
    {
        var appointment = new Appointment
        {
            DoctorId = doctor.Id,
            PatientId = patient.Id,
            AppointmentCode = $"A{Guid.NewGuid().ToString()[..6]}",
            ScheduledAt = at,
            Status = "Scheduled"
        };
        _clinic.Db.Appointments.Add(appointment);
        _clinic.Db.SaveChanges();
        return appointment;
    }

    // --- Saving a block -------------------------------------------------

    [Fact]
    public async Task A_window_blocks_only_its_own_hours()
    {
        var doctor = _clinic.AddDoctor();

        var saved = await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00", "Hospital round"));
        Assert.Equal(200, Payload.StatusOf(saved));

        var availability = _clinic.Availability();
        Assert.NotNull(await availability.BlockCovering(doctor.Id, _date.AddHours(10)));
        Assert.Null(await availability.BlockCovering(doctor.Id, _date.AddHours(14)));
    }

    [Fact]
    public async Task A_whole_day_block_closes_the_date()
    {
        var doctor = _clinic.AddDoctor();

        await Desk().AddDayOff(doctor.Id, WholeDay(_date, "Leave"));

        var availability = _clinic.Availability();
        Assert.NotNull(await availability.BlockCovering(doctor.Id, _date.AddHours(8)));
        Assert.NotNull(await availability.BlockCovering(doctor.Id, _date.AddHours(17)));
    }

    [Fact]
    public async Task Several_windows_can_sit_on_one_date()
    {
        var doctor = _clinic.AddDoctor();
        var desk = Desk();

        Assert.Equal(200, Payload.StatusOf(
            await desk.AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"))));
        Assert.Equal(200, Payload.StatusOf(
            await desk.AddDayOff(doctor.Id, Window(_date, "14:00", "16:00"))));

        Assert.Equal(2, await _clinic.Db.DoctorDaysOff
            .CountAsync(d => d.DoctorId == doctor.Id && d.Date == _date));
    }

    [Fact]
    public async Task An_overlapping_window_is_refused()
    {
        var doctor = _clinic.AddDoctor();
        var desk = Desk();

        await desk.AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"));
        var clash = await desk.AddDayOff(doctor.Id, Window(_date, "10:00", "12:00"));

        Assert.Equal(409, Payload.StatusOf(clash));
        Assert.Equal(1, await _clinic.Db.DoctorDaysOff.CountAsync(d => d.DoctorId == doctor.Id));
    }

    [Fact]
    public async Task A_window_that_ends_before_it_starts_is_refused()
    {
        var doctor = _clinic.AddDoctor();

        var backwards = await Desk().AddDayOff(doctor.Id, Window(_date, "14:00", "09:00"));
        Assert.Equal(400, Payload.StatusOf(backwards));

        var zeroLength = await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "09:00"));
        Assert.Equal(400, Payload.StatusOf(zeroLength));

        Assert.False(await _clinic.Db.DoctorDaysOff.AnyAsync());
    }

    [Fact]
    public async Task A_part_day_block_needs_both_times()
    {
        var doctor = _clinic.AddDoctor();

        Assert.Equal(400, Payload.StatusOf(
            await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", ""))));
        Assert.Equal(400, Payload.StatusOf(
            await Desk().AddDayOff(doctor.Id, Window(_date, "", "11:00"))));
    }

    [Fact]
    public async Task A_block_belongs_to_the_doctor_it_was_set_for()
    {
        var away = _clinic.AddDoctor("Ana", "Reyes");
        var working = _clinic.AddDoctor("Luis", "Santos");

        await Desk().AddDayOff(away.Id, WholeDay(_date));

        Assert.NotNull(await _clinic.Availability().BlockCovering(away.Id, _date.AddHours(10)));
        Assert.Null(await _clinic.Availability().BlockCovering(working.Id, _date.AddHours(10)));
    }

    // --- Appointments already in the way --------------------------------

    [Fact]
    public async Task An_appointment_in_the_window_stops_the_save_and_is_reported()
    {
        var doctor = _clinic.AddDoctor();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var booking = Book(doctor, patient, _date.AddHours(10));

        var refused = await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"));

        Assert.Equal(409, Payload.StatusOf(refused));
        var body = Payload.Body(refused);
        Assert.True(Payload.Value<bool>(body, "requiresConfirmation"));

        var conflicts = (System.Collections.IEnumerable)Payload.Value(body, "conflicts")!;
        Assert.Single(conflicts.Cast<object>());

        // Nothing saved, and nothing done to the appointment.
        Assert.False(await _clinic.Db.DoctorDaysOff.AnyAsync());
        Assert.Equal("Scheduled", _clinic.Db.Appointments.AsNoTracking()
            .Single(a => a.Id == booking.Id).Status);
    }

    [Fact]
    public async Task Confirming_blocks_the_time_and_still_leaves_the_appointment_alone()
    {
        var doctor = _clinic.AddDoctor();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var booking = Book(doctor, patient, _date.AddHours(10));

        var saved = await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"), force: true);

        Assert.Equal(200, Payload.StatusOf(saved));
        Assert.True(await _clinic.Db.DoctorDaysOff.AnyAsync());

        var after = _clinic.Db.Appointments.AsNoTracking().Single(a => a.Id == booking.Id);
        Assert.Equal("Scheduled", after.Status);
        Assert.False(after.IsArchived);
        Assert.Equal(_date.AddHours(10), after.ScheduledAt);
    }

    [Fact]
    public async Task An_appointment_outside_the_window_is_not_a_conflict()
    {
        var doctor = _clinic.AddDoctor();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        Book(doctor, patient, _date.AddHours(15));

        var saved = await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"));

        Assert.Equal(200, Payload.StatusOf(saved));
    }

    [Fact]
    public async Task A_cancelled_appointment_is_not_in_the_way()
    {
        var doctor = _clinic.AddDoctor();
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var booking = Book(doctor, patient, _date.AddHours(10));
        booking.Status = "Cancelled";
        _clinic.Db.SaveChanges();

        Assert.Equal(200, Payload.StatusOf(
            await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00"))));
    }

    // --- Changing and removing ------------------------------------------

    [Fact]
    public async Task A_block_can_be_edited_without_clashing_with_itself()
    {
        var doctor = _clinic.AddDoctor();
        var created = Payload.Body(await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00")));
        var dayOff = Payload.Value<DoctorsController.DayOffDto>(created, "dayOff");

        var changed = await Desk().UpdateDayOff(doctor.Id, dayOff.Id, Window(_date, "09:00", "12:00"));

        Assert.Equal(200, Payload.StatusOf(changed));
        var saved = _clinic.Db.DoctorDaysOff.AsNoTracking().Single(d => d.Id == dayOff.Id);
        Assert.Equal("12:00", saved.EndTime);
    }

    [Fact]
    public async Task An_edit_can_turn_a_window_into_a_whole_day()
    {
        var doctor = _clinic.AddDoctor();
        var created = Payload.Body(await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00")));
        var dayOff = Payload.Value<DoctorsController.DayOffDto>(created, "dayOff");

        await Desk().UpdateDayOff(doctor.Id, dayOff.Id, WholeDay(_date, "Leave"));

        var saved = _clinic.Db.DoctorDaysOff.AsNoTracking().Single(d => d.Id == dayOff.Id);
        Assert.True(saved.IsAllDay);
        Assert.Equal(string.Empty, saved.StartTime);
        Assert.NotNull(await _clinic.Availability().BlockCovering(doctor.Id, _date.AddHours(16)));
    }

    [Fact]
    public async Task A_block_can_be_removed()
    {
        var doctor = _clinic.AddDoctor();
        var created = Payload.Body(await Desk().AddDayOff(doctor.Id, WholeDay(_date)));
        var dayOff = Payload.Value<DoctorsController.DayOffDto>(created, "dayOff");

        await Desk().RemoveDayOff(doctor.Id, dayOff.Id);

        Assert.False(await _clinic.Db.DoctorDaysOff.AnyAsync(d => d.Id == dayOff.Id));
        Assert.Null(await _clinic.Availability().BlockCovering(doctor.Id, _date.AddHours(10)));
    }

    [Fact]
    public async Task The_list_puts_whole_days_first_then_the_windows_in_order()
    {
        var doctor = _clinic.AddDoctor();
        var desk = Desk();
        var later = _date.AddDays(1);

        await desk.AddDayOff(doctor.Id, Window(later, "14:00", "16:00"));
        await desk.AddDayOff(doctor.Id, Window(later, "09:00", "11:00"));
        await desk.AddDayOff(doctor.Id, WholeDay(_date));

        var body = Payload.Body(await desk.GetDaysOff(doctor.Id));
        var rows = Payload.Value<List<DoctorsController.DayOffDto>>(body, "data");

        Assert.Equal(new[] { "all day", "9:00 AM - 11:00 AM", "2:00 PM - 4:00 PM" },
            rows.Select(r => r.Window).ToArray());
    }

    // --- What booking sees ----------------------------------------------

    [Fact]
    public async Task Booking_is_refused_inside_a_window_and_allowed_outside_it()
    {
        var doctor = _clinic.AddDoctor();
        await Desk().AddDayOff(doctor.Id, Window(_date, "09:00", "11:00", "Hospital round"));

        var availability = _clinic.Availability();

        var inside = await availability.BookingRefusalAsync(doctor, _date.AddHours(10));
        Assert.NotNull(inside);
        Assert.Contains("Hospital round", inside);
        Assert.Contains("9:00 AM", inside);

        Assert.Null(await availability.BookingRefusalAsync(doctor, _date.AddHours(14)));
    }

    [Fact]
    public async Task Booking_is_refused_all_day_on_a_whole_day_block()
    {
        var doctor = _clinic.AddDoctor();
        await Desk().AddDayOff(doctor.Id, WholeDay(_date, "Leave"));

        var availability = _clinic.Availability();
        Assert.NotNull(await availability.BookingRefusalAsync(doctor, _date.AddHours(8)));
        Assert.NotNull(await availability.BookingRefusalAsync(doctor, _date.AddHours(19)));
        Assert.Null(await availability.BookingRefusalAsync(doctor, _date.AddDays(1).AddHours(10)));
    }
}
