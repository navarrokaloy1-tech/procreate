using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProCreateApi.Controllers;
using ProCreateApi.Models;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Pdf;

namespace ProCreateApi.Tests;

/// <summary>
/// Who may change a consultation note, and what the chart says about one that
/// has been changed.
///
/// Every case goes through the controller with an account behind it, because
/// the rule is enforced from the token: a test that called the data layer
/// would prove nothing about a request made straight to the API with the
/// buttons never drawn.
/// </summary>
public class SoapNotePermissionTests : IDisposable
{
    private readonly TestClinic _clinic = new();

    private PatientChartController Chart(int userId, string username, string role) =>
        TestClinic.As(
            new PatientChartController(
                _clinic.Db, new ClinicSettings(),
                new ResultSheetPdf(new FakeEnvironment()), _clinic.Audit()),
            TestClinic.Account(userId, username, role));

    private static SoapNoteInput Edit(string complaint) =>
        new("Simple", "Main", DateTime.UtcNow, complaint, "", "", "", "Rest", null);

    public void Dispose() => _clinic.Dispose();

    // --- Who may edit ---------------------------------------------------

    [Fact]
    public async Task The_doctor_who_wrote_the_note_may_edit_it()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        var result = await Chart(41, "dr.reyes", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        Assert.Equal(200, Payload.StatusOf(result));
        Assert.Equal("Fever", _clinic.Db.SoapNotes.AsNoTracking()
            .Single(s => s.Id == note.Id).ChiefComplaint);
    }

    [Fact]
    public async Task Another_doctor_may_not_edit_it()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        var result = await Chart(42, "dr.santos", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        Assert.Equal(403, Payload.StatusOf(result));
        Assert.Equal("Headache", _clinic.Db.SoapNotes.AsNoTracking()
            .Single(s => s.Id == note.Id).ChiefComplaint);
    }

    [Fact]
    public async Task The_clinic_administrator_may_not_edit_it()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        // Deleting a note is an administrative act; rewriting its clinical
        // content is not, and stays the author's alone.
        var result = await Chart(2, "clinic.admin", Roles.Admin)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        Assert.Equal(403, Payload.StatusOf(result));
        Assert.Equal("Headache", _clinic.Db.SoapNotes.AsNoTracking()
            .Single(s => s.Id == note.Id).ChiefComplaint);
    }

    [Fact]
    public async Task A_note_from_before_creator_ids_falls_back_to_the_username()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        note.CreatedByUserId = null;
        _clinic.Db.SaveChanges();

        // A different account id, the same username: still the author.
        var mine = await Chart(99, "dr.reyes", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));
        Assert.Equal(200, Payload.StatusOf(mine));

        var theirs = await Chart(99, "dr.santos", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Cough"));
        Assert.Equal(403, Payload.StatusOf(theirs));
    }

    // --- Who may delete -------------------------------------------------

    [Fact]
    public async Task Only_the_clinic_administrator_may_delete_a_note()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        var byAuthor = await Chart(41, "dr.reyes", Roles.Doctor)
            .DeleteSoapNote(patient.Id, note.Id);
        Assert.Equal(403, Payload.StatusOf(byAuthor));

        var bySecretary = await Chart(3, "front.desk", Roles.Secretary)
            .DeleteSoapNote(patient.Id, note.Id);
        Assert.Equal(403, Payload.StatusOf(bySecretary));

        var byStaff = await Chart(4, "medtech", Roles.Staff)
            .DeleteSoapNote(patient.Id, note.Id);
        Assert.Equal(403, Payload.StatusOf(byStaff));

        Assert.True(_clinic.Db.SoapNotes.Any(s => s.Id == note.Id));

        var byAdmin = await Chart(2, "clinic.admin", Roles.Admin)
            .DeleteSoapNote(patient.Id, note.Id);
        Assert.Equal(204, Payload.StatusOf(byAdmin));
        Assert.False(_clinic.Db.SoapNotes.Any(s => s.Id == note.Id));
    }

    [Fact]
    public async Task An_account_left_on_the_retired_super_admin_role_still_deletes()
    {
        // The merge did not rewrite anybody's row, so a stored "SuperAdmin"
        // has to keep working as the administrator it was folded into.
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        var result = await Chart(1, "root", Roles.RetiredSuperAdmin)
            .DeleteSoapNote(patient.Id, note.Id);

        Assert.Equal(204, Payload.StatusOf(result));
        Assert.False(_clinic.Db.SoapNotes.Any(s => s.Id == note.Id));
    }

    [Fact]
    public async Task A_deletion_leaves_an_audit_entry_behind_it()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        await Chart(2, "clinic.admin", Roles.Admin).DeleteSoapNote(patient.Id, note.Id);

        var entry = _clinic.Db.AuditLogs.Single(a =>
            a.EntityType == AuditEntities.SoapNote && a.EntityId == note.Id);

        Assert.Equal(AuditActions.Deleted, entry.Action);
        Assert.Equal(Roles.Admin, entry.PerformedByRole);
        Assert.Contains("dr.reyes", entry.Details);
    }

    // --- What an edit does to the record --------------------------------

    [Fact]
    public async Task An_edit_keeps_the_original_author_and_creation_time()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var written = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        var note = _clinic.AddSoapNote(patient.Id, 41, "dr.reyes", written);

        await Chart(41, "dr.reyes", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        var saved = _clinic.Db.SoapNotes.AsNoTracking().Single(s => s.Id == note.Id);

        Assert.Equal(41, saved.CreatedByUserId);
        Assert.Equal("dr.reyes", saved.CreatedBy);
        Assert.Equal(written, saved.CreatedAt);
        Assert.NotNull(saved.LastEditedAt);
        Assert.Equal("dr.reyes", saved.LastEditedBy);
    }

    [Fact]
    public async Task A_new_note_takes_its_author_from_the_token_not_the_body()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var result = await Chart(41, "dr.reyes", Roles.Doctor)
            .CreateSoapNote(patient.Id, Edit("Headache"));

        var body = Payload.Body(result);
        Assert.Equal(41, Payload.Value<int?>(body, "CreatedByUserId"));
        Assert.Equal("dr.reyes", Payload.Value<string>(body, "CreatedBy"));

        // Nothing has been edited yet, so nothing says so.
        Assert.False(Payload.Value<bool>(body, "isEdited"));
        Assert.False(Payload.Value<bool>(body, "showEditedMarker"));
        Assert.Null(Payload.Value(body, "LastEditedAt"));
    }

    // --- The "Edited" marker --------------------------------------------

    [Fact]
    public async Task An_edit_within_a_day_of_writing_is_marked()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, 41, "dr.reyes",
            DateTime.UtcNow.AddHours(-2));

        var result = await Chart(41, "dr.reyes", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        var body = Payload.Body(result);
        Assert.True(Payload.Value<bool>(body, "isEdited"));
        Assert.True(Payload.Value<bool>(body, "showEditedMarker"));
    }

    [Fact]
    public async Task An_edit_long_afterwards_is_not_marked_but_is_still_allowed()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        var note = _clinic.AddSoapNote(patient.Id, 41, "dr.reyes",
            DateTime.UtcNow.AddDays(-14));

        var result = await Chart(41, "dr.reyes", Roles.Doctor)
            .UpdateSoapNote(patient.Id, note.Id, Edit("Fever"));

        // The 24 hours is a display rule. The edit itself goes through.
        Assert.Equal(200, Payload.StatusOf(result));
        Assert.Equal("Fever", _clinic.Db.SoapNotes.AsNoTracking()
            .Single(s => s.Id == note.Id).ChiefComplaint);

        var body = Payload.Body(result);
        Assert.True(Payload.Value<bool>(body, "isEdited"));
        Assert.False(Payload.Value<bool>(body, "showEditedMarker"));
    }

    [Fact]
    public async Task A_note_nobody_has_edited_carries_no_marker()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        _clinic.AddSoapNote(patient.Id, 41, "dr.reyes", DateTime.UtcNow.AddDays(-3));

        var result = await Chart(41, "dr.reyes", Roles.Doctor).GetSoapNotes(patient.Id);
        var note = Notes(result).Single();

        Assert.False(Payload.Value<bool>(note, "isEdited"));
        Assert.False(Payload.Value<bool>(note, "showEditedMarker"));
    }

    // --- What the chart tells each caller it may do ----------------------

    [Fact]
    public async Task The_chart_tells_each_caller_which_buttons_belong_to_them()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");
        _clinic.AddSoapNote(patient.Id, 41, "dr.reyes");

        var author = Notes(await Chart(41, "dr.reyes", Roles.Doctor)
            .GetSoapNotes(patient.Id)).Single();
        Assert.True(Payload.Value<bool>(author, "canEdit"));
        Assert.False(Payload.Value<bool>(author, "canDelete"));

        var other = Notes(await Chart(42, "dr.santos", Roles.Doctor)
            .GetSoapNotes(patient.Id)).Single();
        Assert.False(Payload.Value<bool>(other, "canEdit"));
        Assert.False(Payload.Value<bool>(other, "canDelete"));

        var administrator = Notes(await Chart(2, "clinic.admin", Roles.Admin)
            .GetSoapNotes(patient.Id)).Single();
        Assert.False(Payload.Value<bool>(administrator, "canEdit"));
        Assert.True(Payload.Value<bool>(administrator, "canDelete"));
    }

    // --- Who the chart says wrote it -------------------------------------

    [Fact]
    public async Task The_chart_names_the_person_who_wrote_the_note_not_their_login()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        // The schema seeds a doctor account, so take that one where it is there.
        var author = _clinic.Db.Users.FirstOrDefault(u => u.Username == "doctor")
            ?? _clinic.AddUser("doctor", Roles.Doctor);
        author.FullName = "Dr. Maria Lopez";
        _clinic.Db.SaveChanges();

        // Filed under the login, which is what every row written before this
        // holds. The chart should still say who that is.
        _clinic.AddSoapNote(patient.Id, author.Id, "doctor");

        var note = Notes(await Chart(author.Id, "doctor", Roles.Doctor)
            .GetSoapNotes(patient.Id)).Single();

        Assert.Equal("Dr. Maria Lopez", Payload.Value<string>(note, "CreatedBy"));
    }

    [Fact]
    public async Task A_note_whose_author_is_gone_keeps_the_name_it_was_filed_under()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        // No account by this id or name: the clinician has left and their
        // account went with them. The note is still theirs.
        _clinic.AddSoapNote(patient.Id, authorId: 41, authorName: "dr.reyes");

        var note = Notes(await Chart(41, "dr.reyes", Roles.Doctor)
            .GetSoapNotes(patient.Id)).Single();

        Assert.Equal("dr.reyes", Payload.Value<string>(note, "CreatedBy"));
    }

    [Fact]
    public async Task A_new_note_is_filed_under_its_author_s_name()
    {
        var patient = _clinic.AddPatient("Juan", "Dela Cruz");

        var chart = TestClinic.As(
            new PatientChartController(
                _clinic.Db, new ClinicSettings(),
                new ResultSheetPdf(new FakeEnvironment()), _clinic.Audit()),
            new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "41"),
                new Claim(ClaimTypes.Name, "doctor"),
                new Claim(ClaimTypes.Role, Roles.Doctor),
                new Claim("fullName", "Dr. Maria Lopez")
            }, "TestAuth")));

        await chart.CreateSoapNote(patient.Id, Edit("Headache"));

        var saved = _clinic.Db.SoapNotes.AsNoTracking().Single();
        Assert.Equal("Dr. Maria Lopez", saved.CreatedBy);
        Assert.Equal(41, saved.CreatedByUserId);
    }

    private static List<object> Notes(IActionResult result)
    {
        var body = Payload.Body(result);
        var data = Payload.Value(body, "data")!;
        return ((System.Collections.IEnumerable)data).Cast<object>().ToList();
    }
}
