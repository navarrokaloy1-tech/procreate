using System.Globalization;
using System.Text.Json;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Auth;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Lab;
using ProCreateApi.Services.Pdf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace ProCreateApi.Controllers;

/// <summary>
/// The clinical record hanging off a patient: allergies, medications, history,
/// vitals, uploaded result files and their diagnostic order history.
///
/// Separate from <see cref="PatientsController"/>, which owns the demographic
/// record. The list sections are replace-all rather than per-row CRUD: the UI
/// edits each one as a whole list and saves it, so a partial API would only
/// give the client more ways to leave the chart half-written.
/// </summary>
[ApiController]
[Route("api/patients/{patientId:int}")]
public class PatientChartController : ControllerBase
{
    /// <summary>A document (scan/image/PDF); larger belongs in a document system.</summary>
    private const long MaxDocumentBytes = 10 * 1024 * 1024;

    /// <summary>A lab video (ultrasound clip, etc.) — larger than a still, so its own cap.</summary>
    private const long MaxVideoBytes = 100 * 1024 * 1024;

    /// <summary>
    /// A file filed with a note. Larger than a patient document's cap, because
    /// this is usually somebody else's chart scanned in one go rather than a
    /// single result page, and a scanned chart of any length runs well past
    /// ten megabytes.
    /// </summary>
    private const long MaxAttachmentBytes = 25 * 1024 * 1024;

    /// <summary>What a patient document may be. Kept in step with the UI accept list.</summary>
    private static readonly HashSet<string> DocumentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf", "image/png", "image/jpeg", "image/jpg", "image/webp"
    };

    private static readonly HashSet<string> VideoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "video/mp4", "video/webm", "video/quicktime"
    };

    private static bool IsVideo(string contentType, string fileName)
    {
        if (VideoTypes.Contains(contentType)) return true;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".mp4" or ".webm" or ".mov";
    }

    private readonly AppDbContext _db;
    private readonly ClinicSettings _clinic;
    private readonly ResultSheetPdf _pdf;
    private readonly AuditTrail _audit;

    public PatientChartController(
        AppDbContext db, ClinicSettings clinic, ResultSheetPdf pdf, AuditTrail audit)
    {
        _db = db;
        _clinic = clinic;
        _pdf = pdf;
        _audit = audit;
    }

    // ----------------------------------------------------------
    // The whole chart in one call
    // ----------------------------------------------------------

    [HttpGet("chart")]
    public async Task<IActionResult> GetChart(int patientId)
    {
        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.Id == patientId);
        if (patient is null) return NotFound(new { message = "Patient not found." });

        var allergies = await _db.PatientAllergies
            .Where(a => a.PatientId == patientId)
            .OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.Substance, a.Severity, a.Reaction })
            .ToListAsync();

        var medications = await _db.PatientMedications
            .Where(m => m.PatientId == patientId)
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.Name, m.Dosage, m.Frequency, m.Notes })
            .ToListAsync();

        var conditions = await _db.PatientConditions
            .Where(c => c.PatientId == patientId)
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Condition, c.DiagnosedOn, c.Notes })
            .ToListAsync();

        var vitals = await _db.VitalSignRecords
            .Where(v => v.PatientId == patientId)
            .OrderByDescending(v => v.RecordedAt)
            .Select(v => new
            {
                v.Id, v.RecordedAt, v.RecordedBy,
                v.SystolicBp, v.DiastolicBp, v.HeartRate, v.RespiratoryRate,
                v.TemperatureC, v.WeightKg, v.HeightCm, v.OxygenSaturation, v.Notes
            })
            .ToListAsync();

        // Content is deliberately not projected here: the list needs metadata only.
        var documents = await _db.PatientDocuments
            .Where(d => d.PatientId == patientId)
            .OrderByDescending(d => d.ResultDate).ThenByDescending(d => d.Id)
            .Select(d => new
            {
                d.Id, d.Department, d.FileName, d.ContentType,
                d.SizeBytes, d.ResultDate, d.UploadedBy, d.UploadedAt
            })
            .ToListAsync();

        var orders = await _db.LabOrders
            .Include(o => o.Visit)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Where(o => o.Visit.PatientId == patientId)
            .OrderByDescending(o => o.Id)
            .ToListAsync();

        var soapRows = await _db.SoapNotes
            .Include(s => s.Attachments)
            .Where(s => s.PatientId == patientId)
            .OrderByDescending(s => s.NoteDate).ThenByDescending(s => s.Id)
            .ToListAsync();

        await LoadAuthorNames(soapRows);
        var soapNotes = soapRows.Select(SoapNotePayload).ToList();

        // Two kinds of record make up a patient's diagnostic history: orders,
        // which are work the laboratory has taken in, and bookings, which are
        // work the schedule has promised. The card has only ever listed the
        // first, so a procedure booked on the Appointments board was nowhere to
        // be found here. Both are listed now, newest first, with an order ahead
        // of a booking made the same day — see BookedProcedureRows for which
        // bookings belong here at all.
        var labHistory = orders
            .Select(o => new LabHistoryRow(
                o.Id,
                "order",
                // The test behind the row, so the chart can ask for every other
                // time this same test was run (see GetLabHistory below).
                o.LabTestId,
                LabOrderCode(o),
                o.LabTest.Category.Department,
                o.LabTest.Category.Name,
                o.LabTest.Name,
                o.Status,
                LabStages.For(o.Status, o.LabTest.Category.Department),
                o.IsAbnormal,
                o.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",
                o.ReleasedAt ?? o.ProcessedAt ?? o.Visit.VisitDate,
                o.Visit.VisitCode))
            .Concat(await BookedProcedureRows(patientId, orders))
            .OrderByDescending(r => r.ResultDate)
            .ThenByDescending(r => r.Source)
            .ThenByDescending(r => r.Id)
            .ToList();

        return Ok(new
        {
            patient = new
            {
                patient.Id,
                patient.PatientCode,
                fullName = FullName(patient),
                patient.FirstName,
                patient.MiddleName,
                patient.LastName,
                patient.Suffix,
                patient.DateOfBirth,
                age = LabController.AgeOn(patient.DateOfBirth, DateTime.Today),
                patient.Gender,
                patient.CivilStatus,
                patient.Occupation,
                patient.Nationality,
                patient.BloodType,
                patient.ContactNumber,
                patient.Landline,
                patient.Email,
                address = FullAddress(patient),
                patient.EmergencyContactName,
                patient.EmergencyContactRelationship,
                patient.EmergencyContactNumber,
                patient.PhilHealthNumber,
                patient.SeniorCitizenId,
                patient.PwdId,
                patient.HmoProvider,
                patient.HmoAccountNumber,
                patient.CreatedAt
            },
            allergies,
            medications,
            conditions,
            vitals,
            documents,
            soapNotes,
            labHistory
        });
    }

    // ----------------------------------------------------------
    // One test, every time it has been run for this patient
    // ----------------------------------------------------------

    /// <summary>
    /// Every past reading of a single diagnostic test for a single patient,
    /// newest first, so the chart can put runs of the same test side by side.
    ///
    /// Both halves of the key are in the route and both are applied to the
    /// query, so one request can only ever reach one patient's runs of one
    /// test — there is nothing the client can widen. Nothing about the patient
    /// is projected either: whoever is asking already has the chart open, and
    /// the comparison only needs the readings.
    ///
    /// Only orders that have actually been read come back. A pending, awaited
    /// or cancelled order has no reading to compare, and offering its date
    /// would be offering a column that can never be filled.
    /// </summary>
    [HttpGet("labs/{labTestId:int}/history")]
    public async Task<IActionResult> GetLabHistory(int patientId, int labTestId)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var history = await LoadHistoryAsync(patientId, labTestId);
        if (history is null) return NotFound(new { message = "Test not found." });

        var (test, parameters, entries) = history.Value;

        return Ok(new
        {
            testId = test.Id,
            testCode = test.Code,
            testName = test.Name,
            department = test.Category.Department,
            categoryName = test.Category.Name,
            specimen = test.Specimen,
            // A study with no parameters is written up in prose, not measured,
            // so it is compared as text rather than as a column of numbers.
            resultKind = parameters.Count > 0 ? "parameters" : "narrative",
            parameters = parameters.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                unit = p.Unit,
                referenceRange = ReferenceRangeText(p)
            }),
            entries = entries.Select(e => new
            {
                e.OrderId,
                e.OrderCode,
                e.VisitCode,
                resultDate = e.ResultDate,
                e.Status,
                stage = LabStages.For(e.Status, test.Category.Department),
                e.IsAbnormal,
                e.ResultedBy,
                e.NarrativeFindings,
                values = e.Values.Select(v => new
                {
                    v.ParameterId,
                    v.ParameterName,
                    v.Unit,
                    v.ReferenceRange,
                    v.Value,
                    v.Flag,
                    v.RangeStatus,
                    v.NumericValue,
                    v.Remarks
                })
            })
        });
    }

    /// <summary>
    /// The same comparison as a printable PDF, on the clinic letterhead, so it
    /// can be handed over, filed, or saved as a PDF from the print dialog.
    ///
    /// <paramref name="orderIds"/> narrows it to the dates the reader actually
    /// ticked; left out, every reading on file is printed. The ids are matched
    /// against this patient's readings of this test rather than fetched on
    /// their own, so an id belonging to someone else simply finds nothing.
    /// </summary>
    [HttpGet("labs/{labTestId:int}/history/pdf")]
    public async Task<IActionResult> GetLabHistoryPdf(
        int patientId, int labTestId, [FromQuery] string? orderIds)
    {
        var patient = await _db.Patients.FirstOrDefaultAsync(p => p.Id == patientId);
        if (patient is null) return NotFound(new { message = "Patient not found." });

        var history = await LoadHistoryAsync(patientId, labTestId);
        if (history is null) return NotFound(new { message = "Test not found." });

        var (test, parameters, entries) = history.Value;

        var wanted = (orderIds ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var id) ? id : 0)
            .Where(id => id > 0)
            .ToHashSet();
        if (wanted.Count > 0)
            entries = entries.Where(e => wanted.Contains(e.OrderId)).ToList();

        var patientDto = new ResultDeliveryController.DeliveryPatientDto(
            patient.Id, patient.PatientCode, FullName(patient), patient.Gender,
            patient.DateOfBirth, LabController.AgeOn(patient.DateOfBirth, DateTime.Today),
            patient.Email, patient.ContactNumber);

        var columns = entries
            .Select(e => new HistoryColumn(e.ResultDate, e.OrderCode))
            .ToList();

        // A row per parameter, its cells running in step with the columns above
        // — the grid the screen draws, built from the same data by the same
        // rule. See lab-history.ts, which transposes the identical history.
        var rows = parameters.Select(p => new HistoryParameterRow(
            p.Name,
            p.Unit,
            ReferenceRangeText(p),
            entries.Select(e =>
            {
                var value = e.Values.First(v => v.ParameterId == p.Id);
                return new HistoryCell(
                    value.Value, value.Flag, value.RangeStatus, value.NumericValue is not null);
            }).ToList())).ToList();

        var narratives = entries
            .Select(e => new HistoryNarrative(
                e.ResultDate, e.OrderCode, e.IsAbnormal, e.NarrativeFindings, e.ResultedBy))
            .ToList();

        var sheet = new HistorySheet(
            test.Name, test.Code, test.Category.Name, test.Category.Department,
            columns, rows, narratives);

        byte[]? qrPng = null;
        if (!string.IsNullOrWhiteSpace(patient.PatientCode))
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(patient.PatientCode, QRCodeGenerator.ECCLevel.M);
            qrPng = new PngByteQRCode(data).GetGraphic(20);
        }

        var pdf = _pdf.BuildHistory(_clinic, patientDto, sheet, User.Identity?.Name ?? string.Empty, qrPng);
        return File(pdf, "application/pdf",
            $"Pro-Create {test.Name} History - {patient.PatientCode}.pdf");
    }

    /// <summary>
    /// One patient's read orders of one test, newest first, with every
    /// parameter resolved. Shared by the JSON view and the printed one so the
    /// two can never disagree about what the history is.
    /// </summary>
    private async Task<(LabTest Test, List<TestParameter> Parameters, List<HistoryEntry> Entries)?>
        LoadHistoryAsync(int patientId, int labTestId)
    {
        var test = await _db.LabTests
            .Include(t => t.Category)
            .Include(t => t.Parameters)
            .FirstOrDefaultAsync(t => t.Id == labTestId);
        if (test is null) return null;

        var orders = await _db.LabOrders
            .Include(o => o.Visit)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.Results)
            .Where(o => o.Visit.PatientId == patientId
                        && o.LabTestId == labTestId
                        && ReadStatuses.Contains(o.Status))
            .ToListAsync();

        var parameters = test.Parameters.OrderBy(p => p.Id).ToList();

        // Sorted on the reading date rather than the id, because that is the
        // date the rows show and the one a clinician reads the trend by.
        var entries = orders
            .Select(o => new HistoryEntry(
                o.Id,
                LabOrderCode(o),
                o.Visit.VisitCode,
                o.ReleasedAt ?? o.ProcessedAt ?? o.Visit.VisitDate,
                o.Status,
                o.IsAbnormal,
                o.ResultedBy,
                o.NarrativeFindings,
                parameters.Select(p =>
                {
                    var reading = o.Results.FirstOrDefault(r => r.TestParameterId == p.Id);
                    var numeric = ParseNumber(reading?.Value);
                    return new HistoryValue(
                        p.Id, p.Name, p.Unit, ReferenceRangeText(p),
                        reading?.Value ?? string.Empty,
                        // Blank rather than "Normal" where nothing was entered:
                        // an empty cell has no status to report.
                        string.IsNullOrWhiteSpace(reading?.Value) ? string.Empty : reading!.Flag,
                        RangeStatusFor(p, numeric),
                        numeric,
                        reading?.Remarks ?? string.Empty);
                }).ToList()))
            .OrderByDescending(e => e.ResultDate)
            .ThenByDescending(e => e.OrderId)
            .ToList();

        return (test, parameters, entries);
    }

    private record HistoryEntry(
        int OrderId, string OrderCode, string VisitCode, DateTime ResultDate,
        string Status, bool IsAbnormal, string ResultedBy, string NarrativeFindings,
        List<HistoryValue> Values);

    private record HistoryValue(
        int ParameterId, string ParameterName, string Unit, string ReferenceRange,
        string Value, string Flag, string RangeStatus, decimal? NumericValue, string Remarks);

    /// <summary>Statuses that mean a reading exists. Ordered and collected do not.</summary>
    private static readonly string[] ReadStatuses = { "Resulted", "Released" };

    /// <summary>
    /// Where one reading sits against its own reference range: "High" above the
    /// upper bound, "Low" below the lower one, blank anywhere else. The bounds
    /// are inclusive, so a reading exactly on one is in range.
    ///
    /// This asks nothing of any other reading. A figure is high because it is
    /// above the range, never because it is above last month's — which is the
    /// whole difference between a clinical flag and a trend.
    ///
    /// Blank is also what comes back when there is nothing to judge against: a
    /// reading that is not a number, or a parameter whose bounds are missing or
    /// unparseable. Better no mark than a confident wrong one. Only the bounds
    /// the catalogue actually stores are read, so a one-sided range gives one
    /// possible verdict and a range written in prose gives none.
    ///
    /// The same rule the laboratory console applies when results are encoded
    /// (see LabController.EncodeResults); applied here at read time so the mark
    /// follows the range as it stands today.
    /// </summary>
    private static string RangeStatusFor(TestParameter p, decimal? numeric)
    {
        if (numeric is not { } value) return string.Empty;

        if (ParseNumber(p.NormalMin) is { } min && value < min) return "Low";
        if (ParseNumber(p.NormalMax) is { } max && value > max) return "High";

        return string.Empty;
    }

    /// <summary>
    /// The range as a comparison row should read it: the stored text where the
    /// catalogue has it, otherwise built from whichever bound is set.
    /// </summary>
    private static string ReferenceRangeText(TestParameter p)
    {
        if (!string.IsNullOrWhiteSpace(p.ReferenceRange)) return p.ReferenceRange;
        var hasMin = !string.IsNullOrWhiteSpace(p.NormalMin);
        var hasMax = !string.IsNullOrWhiteSpace(p.NormalMax);
        if (hasMin && hasMax) return $"{p.NormalMin}-{p.NormalMax}";
        if (hasMin) return $"≥ {p.NormalMin}";
        if (hasMax) return $"≤ {p.NormalMax}";
        return string.Empty;
    }

    /// <summary>
    /// A reading only trends if it is a number. "Trace", "Not detected" and
    /// "Reactive" come back as null so the client shows them as written rather
    /// than inventing a difference between them.
    /// </summary>
    private static decimal? ParseNumber(string? value) =>
        decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    // ----------------------------------------------------------
    // SOAP consultation notes - one row per note, appended/edited
    // ----------------------------------------------------------

    [HttpGet("soap-notes")]
    public async Task<IActionResult> GetSoapNotes(int patientId)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var rows = await _db.SoapNotes
            .Include(s => s.Attachments)
            .Where(s => s.PatientId == patientId)
            .OrderByDescending(s => s.NoteDate).ThenByDescending(s => s.Id)
            .ToListAsync();

        await LoadAuthorNames(rows);
        var notes = rows.Select(SoapNotePayload).ToList();

        return Ok(new { total = notes.Count, data = notes });
    }

    [HttpPost("soap-notes")]
    public async Task<IActionResult> CreateSoapNote(int patientId, [FromBody] SoapNoteInput input)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var note = new SoapNote { PatientId = patientId };
        ApplySoapInput(note, input);

        // The author comes off the token. A creator id in the body would be a
        // client telling the server whose note this is.
        note.CreatedBy = User.DisplayName();
        note.CreatedByUserId = User.Id();
        note.CreatedAt = DateTime.UtcNow;
        note.UpdatedAt = note.CreatedAt;
        // Never edited yet, so no marker and no edit stamp.
        note.LastEditedAt = null;
        note.LastEditedBy = string.Empty;
        note.LastEditedByUserId = null;

        _db.SoapNotes.Add(note);
        await _db.SaveChangesAsync();

        _audit.Record(User, AuditEntities.SoapNote, note.Id, AuditActions.Created,
            $"SOAP note for {note.NoteDate:yyyy-MM-dd} created.", patientId);
        await _db.SaveChangesAsync();

        await LoadAuthorNames(new[] { note });
        return Ok(SoapNotePayload(note));
    }

    /// <summary>
    /// Edits one note. Only the doctor who wrote it may: a consultation note is
    /// an account of what that clinician saw and decided, so another doctor
    /// amending it would be putting words in their mouth, and a super
    /// administrator - who may remove a note entirely - is an administrator
    /// rather than a clinician and has no business rewriting the clinical
    /// content either.
    ///
    /// Answered from the token against the stored creator, so the rule holds
    /// for a request made straight to the API with the buttons never drawn.
    /// </summary>
    [HttpPut("soap-notes/{noteId:int}")]
    public async Task<IActionResult> UpdateSoapNote(int patientId, int noteId, [FromBody] SoapNoteInput input)
    {
        var note = await _db.SoapNotes
            .FirstOrDefaultAsync(s => s.Id == noteId && s.PatientId == patientId);
        if (note is null) return NotFound(new { message = "SOAP note not found." });

        var refusal = EditRefusal(note);
        if (refusal is not null) return StatusCode(StatusCodes.Status403Forbidden, new { message = refusal });

        // The creator and the creation stamp survive every edit: they are what
        // the note is attributed to and dated by.
        var createdBy = note.CreatedBy;
        var createdByUserId = note.CreatedByUserId;
        var createdAt = note.CreatedAt;

        ApplySoapInput(note, input);

        note.CreatedBy = createdBy;
        note.CreatedByUserId = createdByUserId;
        note.CreatedAt = createdAt;

        var now = DateTime.UtcNow;
        note.UpdatedAt = now;
        note.LastEditedAt = now;
        note.LastEditedBy = User.DisplayName();
        note.LastEditedByUserId = User.Id();

        _audit.Record(User, AuditEntities.SoapNote, note.Id, AuditActions.Updated,
            $"SOAP note for {note.NoteDate:yyyy-MM-dd} edited by its author.", patientId);

        await _db.SaveChangesAsync();

        await LoadAuthorNames(new[] { note });
        return Ok(SoapNotePayload(note));
    }

    /// <summary>
    /// Removes a note. The clinic administrator only - a consultation note is
    /// part of the clinical record, and taking one out of a chart is an
    /// administrative act, not a clinical one. The note's author cannot do it
    /// either; they edit, and somebody accountable deletes.
    /// </summary>
    [HttpDelete("soap-notes/{noteId:int}")]
    public async Task<IActionResult> DeleteSoapNote(int patientId, int noteId)
    {
        if (!User.IsAdministrator())
            return StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Only a Clinic Administrator can delete a SOAP note." });

        var note = await _db.SoapNotes
            .FirstOrDefaultAsync(s => s.Id == noteId && s.PatientId == patientId);
        if (note is null) return NotFound();

        // The entry outlives the note, so it carries enough to say what went.
        _audit.Record(User, AuditEntities.SoapNote, note.Id, AuditActions.Deleted,
            $"SOAP note for {note.NoteDate:yyyy-MM-dd}, written by " +
            $"{(note.CreatedBy.Length > 0 ? note.CreatedBy : "an unnamed clinician")}, deleted.",
            patientId);

        // The files go with it - the FK cascades.
        _db.SoapNotes.Remove(note);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Why the signed-in account may not edit this note, or null when it may.
    ///
    /// Notes written before the creator id existed carry only a display name;
    /// those fall back to matching the name, which is the best the stored data
    /// allows and is no weaker than what was there before.
    /// </summary>
    private string? EditRefusal(SoapNote note)
    {
        if (User.IsAdministrator())
            return "A Clinic Administrator cannot edit a SOAP note. Only the doctor who wrote it can.";

        if (IsAuthorOf(note)) return null;

        return "Only the doctor who created this SOAP note can edit it.";
    }

    /// <summary>Whether the caller is the note's original author.</summary>
    private bool IsAuthorOf(SoapNote note)
    {
        var callerId = User.Id();

        if (note.CreatedByUserId is int ownerId)
            return callerId == ownerId;

        // Legacy note: no id was stored, so the signed-in username is all
        // there is to match on.
        var caller = User.Username();
        return caller.Length > 0
            && note.CreatedBy.Equals(caller, StringComparison.OrdinalIgnoreCase);
    }

    // ----------------------------------------------------------
    // Files filed with a note
    // ----------------------------------------------------------

    /// <summary>
    /// Attaches one scan, photograph or PDF to a note.
    ///
    /// What this is for is a patient arriving from another clinic: their chart
    /// is scanned or photographed and filed with the consultation written
    /// against it, so whoever reads the note later has the history it was
    /// based on. Images and PDFs only. A study this clinic performed belongs
    /// on the chart instead, under its department and its own date.
    /// </summary>
    [HttpPost("soap-notes/{noteId:int}/attachments")]
    [RequestSizeLimit(MaxAttachmentBytes + 1024 * 64)]
    public async Task<IActionResult> UploadSoapAttachment(
        int patientId, int noteId, [FromForm] IFormFile? file)
    {
        var note = await _db.SoapNotes
            .FirstOrDefaultAsync(s => s.Id == noteId && s.PatientId == patientId);
        if (note is null) return NotFound(new { message = "SOAP note not found." });

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });

        var contentType = string.IsNullOrWhiteSpace(file.ContentType)
            ? "application/octet-stream"
            : file.ContentType;

        if (!DocumentTypes.Contains(contentType))
            return BadRequest(new { message = "Only PDF or image (PNG/JPG/WebP) files can be attached to a note." });

        if (file.Length > MaxAttachmentBytes)
            return BadRequest(new
            {
                message = $"The file is larger than the {MaxAttachmentBytes / (1024 * 1024)} MB limit."
            });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);

        var attachment = new SoapAttachment
        {
            SoapNoteId = note.Id,
            FileName = Path.GetFileName(file.FileName),
            ContentType = contentType,
            SizeBytes = file.Length,
            UploadedBy = User.Identity?.Name ?? string.Empty,
            Content = buffer.ToArray()
        };

        _db.SoapAttachments.Add(attachment);
        await _db.SaveChangesAsync();

        return Ok(new
        {
            attachment.Id, attachment.FileName, attachment.ContentType,
            attachment.SizeBytes, attachment.UploadedBy, attachment.UploadedAt
        });
    }

    /// <summary>Streams the file back, inline, so a PDF opens in the viewer.</summary>
    [HttpGet("soap-notes/{noteId:int}/attachments/{attachmentId:int}")]
    public async Task<IActionResult> GetSoapAttachment(int patientId, int noteId, int attachmentId)
    {
        var attachment = await _db.SoapAttachments
            .Include(a => a.SoapNote)
            .FirstOrDefaultAsync(a => a.Id == attachmentId
                                   && a.SoapNoteId == noteId
                                   && a.SoapNote.PatientId == patientId);
        if (attachment is null) return NotFound();

        Response.Headers.ContentDisposition = $"inline; filename=\"{attachment.FileName}\"";
        return File(attachment.Content, attachment.ContentType);
    }

    [HttpDelete("soap-notes/{noteId:int}/attachments/{attachmentId:int}")]
    public async Task<IActionResult> DeleteSoapAttachment(int patientId, int noteId, int attachmentId)
    {
        var attachment = await _db.SoapAttachments
            .Include(a => a.SoapNote)
            .FirstOrDefaultAsync(a => a.Id == attachmentId
                                   && a.SoapNoteId == noteId
                                   && a.SoapNote.PatientId == patientId);
        if (attachment is null) return NotFound();

        _db.SoapAttachments.Remove(attachment);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Copies a request onto a note, normalising the mode and coded rows.</summary>
    private static void ApplySoapInput(SoapNote note, SoapNoteInput input)
    {
        note.Mode = input.Mode == "Advanced" ? "Advanced" : "Simple";
        note.Clinic = input.Clinic?.Trim() ?? string.Empty;
        note.NoteDate = input.NoteDate ?? DateTime.UtcNow;
        note.ChiefComplaint = input.ChiefComplaint?.Trim() ?? string.Empty;
        note.HistoryOfPresentIllness = input.HistoryOfPresentIllness?.Trim() ?? string.Empty;
        note.ObjectiveRemarks = input.ObjectiveRemarks?.Trim() ?? string.Empty;
        note.Assessment = input.Assessment?.Trim() ?? string.Empty;
        note.Plan = input.Plan?.Trim() ?? string.Empty;

        // Keep only rows with something in them, so empty add-rows are dropped.
        var diagnoses = (input.Diagnoses ?? new List<SoapDiagnosisDto>())
            .Select(d => new SoapDiagnosisDto(
                (d.Description ?? string.Empty).Trim(), (d.Icd10 ?? string.Empty).Trim()))
            .Where(d => d.Description.Length > 0 || d.Icd10.Length > 0)
            .ToList();
        note.DiagnosesJson = diagnoses.Count == 0 ? string.Empty : JsonSerializer.Serialize(diagnoses);
    }

    /// <summary>
    /// How long after a note was written an edit still shows as one.
    ///
    /// Measured from the original creation, not from the last edit: a note
    /// tidied up the same afternoon reads as part of writing it, and one
    /// amended a fortnight later is a change to a filed record and no longer
    /// worth flagging as the same act. This is a display rule only - nothing
    /// here stops a note being edited later.
    /// </summary>
    private static readonly TimeSpan EditedMarkerWindow = TimeSpan.FromHours(24);

    /// <summary>Whether the chart should show "Edited" beside this note's date.</summary>
    internal static bool ShowsEditedMarker(SoapNote s) =>
        s.LastEditedAt is DateTime edited
        && edited - s.CreatedAt <= EditedMarkerWindow;

    /// <summary>
    /// The people a request's notes are attributed to: by account id, and by
    /// login for the older rows that stored one. Filled once per request
    /// rather than once per note, so a chart costs one query however many
    /// notes hang off it.
    /// </summary>
    private Dictionary<int, string> _authorNames = new();
    private Dictionary<string, string> _authorNamesByLogin =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Looks up who wrote a set of notes.
    ///
    /// A chart says who recorded each note, and that is a person: "Dr. Maria
    /// Lopez" wrote it, "doctor" is only how she signs in. The name is read
    /// off the account rather than taken from the row, so notes filed before
    /// this - which stored the login - read properly too, and a name
    /// corrected on the account reaches everything already written.
    /// </summary>
    private async Task LoadAuthorNames(IEnumerable<SoapNote> notes)
    {
        var rows = notes as IReadOnlyCollection<SoapNote> ?? notes.ToList();

        var ids = rows
            .SelectMany(n => new[] { n.CreatedByUserId, n.LastEditedByUserId })
            .OfType<int>()
            .Distinct()
            .ToList();

        var logins = rows
            .Where(n => n.CreatedByUserId is null).Select(n => n.CreatedBy)
            .Concat(rows.Where(n => n.LastEditedByUserId is null).Select(n => n.LastEditedBy))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _authorNames = new Dictionary<int, string>();
        _authorNamesByLogin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0 && logins.Count == 0) return;

        var accounts = await _db.Users
            .Where(u => ids.Contains(u.Id) || logins.Contains(u.Username))
            .Select(u => new { u.Id, u.Username, u.FullName })
            .ToListAsync();

        foreach (var account in accounts)
        {
            var name = string.IsNullOrWhiteSpace(account.FullName)
                ? account.Username
                : account.FullName;

            _authorNames[account.Id] = name;
            _authorNamesByLogin[account.Username] = name;
        }
    }

    /// <summary>
    /// What to show against a note. The account's name where the account is
    /// still there, otherwise whatever the row recorded at the time - a note
    /// written by somebody since removed keeps the name it was filed under
    /// rather than losing its author altogether.
    /// </summary>
    private string AuthorName(int? userId, string stored)
    {
        if (userId is int id && _authorNames.TryGetValue(id, out var byId))
            return byId;

        if (!string.IsNullOrWhiteSpace(stored)
            && _authorNamesByLogin.TryGetValue(stored, out var byLogin))
            return byLogin;

        return stored;
    }

    private object SoapNotePayload(SoapNote s) => new
    {
        s.Id,
        s.Mode,
        s.Clinic,
        s.NoteDate,
        s.ChiefComplaint,
        s.HistoryOfPresentIllness,
        s.ObjectiveRemarks,
        s.Assessment,
        s.Plan,
        diagnoses = ParseDiagnoses(s.DiagnosesJson),

        // Who wrote it, as a person rather than as a login.
        CreatedBy = AuthorName(s.CreatedByUserId, s.CreatedBy),
        s.CreatedByUserId,
        s.CreatedAt,
        s.LastEditedAt,
        LastEditedBy = AuthorName(s.LastEditedByUserId, s.LastEditedBy),

        // Whether this note has ever been saved as an edit, and whether that
        // edit falls inside the marker window. Worked out here so the chart,
        // the editor and anything else reading a note all say the same thing.
        isEdited = s.LastEditedAt is not null,
        showEditedMarker = ShowsEditedMarker(s),

        // What this caller may do with it. The server enforces both rules
        // regardless; these only decide whether a button is drawn.
        canEdit = EditRefusal(s) is null,
        canDelete = User.IsAdministrator(),

        attachments = (s.Attachments ?? new List<SoapAttachment>())
            .OrderBy(a => a.UploadedAt)
            .Select(a => new
            {
                a.Id, a.FileName, a.ContentType, a.SizeBytes, a.UploadedBy, a.UploadedAt
            })
            .ToList()
    };

    private static List<SoapDiagnosisDto> ParseDiagnoses(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<SoapDiagnosisDto>();
        try
        {
            return JsonSerializer.Deserialize<List<SoapDiagnosisDto>>(json) ?? new List<SoapDiagnosisDto>();
        }
        catch (JsonException)
        {
            return new List<SoapDiagnosisDto>();
        }
    }

    // ----------------------------------------------------------
    // Allergies / medications / history - replace the whole list
    // ----------------------------------------------------------

    [HttpPut("allergies")]
    public async Task<IActionResult> ReplaceAllergies(int patientId, [FromBody] AllergyListRequest request)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var existing = await _db.PatientAllergies.Where(a => a.PatientId == patientId).ToListAsync();
        _db.PatientAllergies.RemoveRange(existing);

        foreach (var item in request.Items ?? new List<AllergyInput>())
        {
            if (string.IsNullOrWhiteSpace(item.Substance)) continue;
            _db.PatientAllergies.Add(new PatientAllergy
            {
                PatientId = patientId,
                Substance = item.Substance.Trim(),
                Severity = item.Severity?.Trim() ?? string.Empty,
                Reaction = item.Reaction?.Trim() ?? string.Empty
            });
        }

        await _db.SaveChangesAsync();
        return Ok(new { message = "Allergies updated." });
    }

    [HttpPut("medications")]
    public async Task<IActionResult> ReplaceMedications(int patientId, [FromBody] MedicationListRequest request)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var existing = await _db.PatientMedications.Where(m => m.PatientId == patientId).ToListAsync();
        _db.PatientMedications.RemoveRange(existing);

        foreach (var item in request.Items ?? new List<MedicationInput>())
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            _db.PatientMedications.Add(new PatientMedication
            {
                PatientId = patientId,
                Name = item.Name.Trim(),
                Dosage = item.Dosage?.Trim() ?? string.Empty,
                Frequency = item.Frequency?.Trim() ?? string.Empty,
                Notes = item.Notes?.Trim() ?? string.Empty
            });
        }

        await _db.SaveChangesAsync();
        return Ok(new { message = "Medications updated." });
    }

    [HttpPut("conditions")]
    public async Task<IActionResult> ReplaceConditions(int patientId, [FromBody] ConditionListRequest request)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var existing = await _db.PatientConditions.Where(c => c.PatientId == patientId).ToListAsync();
        _db.PatientConditions.RemoveRange(existing);

        foreach (var item in request.Items ?? new List<ConditionInput>())
        {
            if (string.IsNullOrWhiteSpace(item.Condition)) continue;
            _db.PatientConditions.Add(new PatientCondition
            {
                PatientId = patientId,
                Condition = item.Condition.Trim(),
                DiagnosedOn = item.DiagnosedOn?.Trim() ?? string.Empty,
                Notes = item.Notes?.Trim() ?? string.Empty
            });
        }

        await _db.SaveChangesAsync();
        return Ok(new { message = "Medical history updated." });
    }

    // ----------------------------------------------------------
    // Vital signs - appended, never edited in place
    // ----------------------------------------------------------

    [HttpPost("vitals")]
    public async Task<IActionResult> AddVitals(int patientId, [FromBody] VitalsInput input)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });

        var record = new VitalSignRecord
        {
            PatientId = patientId,
            RecordedAt = input.RecordedAt ?? DateTime.UtcNow,
            RecordedBy = input.RecordedBy?.Trim() ?? string.Empty,
            SystolicBp = input.SystolicBp,
            DiastolicBp = input.DiastolicBp,
            HeartRate = input.HeartRate,
            RespiratoryRate = input.RespiratoryRate,
            TemperatureC = input.TemperatureC,
            WeightKg = input.WeightKg,
            HeightCm = input.HeightCm,
            OxygenSaturation = input.OxygenSaturation,
            Notes = input.Notes?.Trim() ?? string.Empty
        };

        _db.VitalSignRecords.Add(record);
        await _db.SaveChangesAsync();
        return Ok(new { record.Id });
    }

    [HttpDelete("vitals/{vitalId:int}")]
    public async Task<IActionResult> DeleteVitals(int patientId, int vitalId)
    {
        var record = await _db.VitalSignRecords
            .FirstOrDefaultAsync(v => v.Id == vitalId && v.PatientId == patientId);
        if (record is null) return NotFound();

        _db.VitalSignRecords.Remove(record);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // ----------------------------------------------------------
    // Result files
    // ----------------------------------------------------------

    [HttpPost("documents")]
    [RequestSizeLimit(MaxVideoBytes + 1024 * 64)]
    public async Task<IActionResult> UploadDocument(
        int patientId,
        [FromForm] IFormFile? file,
        [FromForm] string? department,
        [FromForm] DateTime? resultDate,
        [FromForm] string? uploadedBy)
    {
        if (!await PatientExists(patientId)) return NotFound(new { message = "Patient not found." });
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });

        var contentType = string.IsNullOrWhiteSpace(file.ContentType)
            ? "application/octet-stream"
            : file.ContentType;
        var isVideo = IsVideo(contentType, file.FileName);

        // A document and a video are allowed different sizes; anything else is refused.
        if (!isVideo && !DocumentTypes.Contains(contentType))
            return BadRequest(new { message = "Only PDF, image (PNG/JPG/WebP) or video (MP4/WebM/MOV) files are accepted." });

        var cap = isVideo ? MaxVideoBytes : MaxDocumentBytes;
        if (file.Length > cap)
            return BadRequest(new { message = $"The file is larger than the {cap / (1024 * 1024)} MB limit." });

        var dept = Departments.All.Contains(department) ? department! : Departments.Laboratory;

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);

        var document = new PatientDocument
        {
            PatientId = patientId,
            Department = dept,
            FileName = Path.GetFileName(file.FileName),
            ContentType = contentType,
            SizeBytes = file.Length,
            ResultDate = resultDate ?? DateTime.Today,
            UploadedBy = uploadedBy?.Trim() ?? string.Empty,
            Content = buffer.ToArray()
        };

        _db.PatientDocuments.Add(document);
        await _db.SaveChangesAsync();

        return Ok(new
        {
            document.Id, document.Department, document.FileName,
            document.ContentType, document.SizeBytes, document.ResultDate,
            document.UploadedBy, document.UploadedAt
        });
    }

    /// <summary>
    /// Streams the file back. Served inline so a PDF opens in the built-in
    /// viewer rather than downloading, which is what "view result" should do.
    /// </summary>
    [HttpGet("documents/{documentId:int}")]
    public async Task<IActionResult> GetDocument(int patientId, int documentId)
    {
        var document = await _db.PatientDocuments
            .FirstOrDefaultAsync(d => d.Id == documentId && d.PatientId == patientId);
        if (document is null) return NotFound();

        Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";
        return File(document.Content, document.ContentType);
    }

    [HttpDelete("documents/{documentId:int}")]
    public async Task<IActionResult> DeleteDocument(int patientId, int documentId)
    {
        var document = await _db.PatientDocuments
            .FirstOrDefaultAsync(d => d.Id == documentId && d.PatientId == patientId);
        if (document is null) return NotFound();

        _db.PatientDocuments.Remove(document);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // ----------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------

    private Task<bool> PatientExists(int patientId) =>
        _db.Patients.AnyAsync(p => p.Id == patientId);

    private static string FullName(Patient p) =>
        string.Join(" ", new[] { p.FirstName, p.MiddleName, p.LastName, p.Suffix }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>Street line plus whichever parts of the structured address are set.</summary>
    private static string FullAddress(Patient p) =>
        string.Join(", ", new[] { p.Address, p.City, p.Province, p.Region, p.ZipCode }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>
    /// One row of the chart's diagnostic history. An order and a booking are
    /// different records with different keys, so both are flattened onto this
    /// shape before the card is built; <c>Source</c> is what tells them apart
    /// on the client, which may not offer a booking the things only an order
    /// has — a result to open, a reading to compare.
    /// </summary>
    private record LabHistoryRow(
        int Id, string Source, int LabTestId, string OrderCode, string Department,
        string CategoryName, string TestName, string Status, string Stage,
        bool IsAbnormal, string ResultKind, DateTime ResultDate, string VisitCode);

    /// <summary>Bookings that will not be performed, so leave no diagnostic trail.</summary>
    private static readonly HashSet<string> DroppedBookingStatuses =
        new(StringComparer.OrdinalIgnoreCase) { "Cancelled", "NoShow" };

    /// <summary>
    /// This patient's booked diagnostic procedures, as chart rows.
    ///
    /// Nothing in the schedule writes to LabOrders — an appointment is a
    /// booking, and the chart was reading orders only, which is why a procedure
    /// booked on the Appointments board never appeared. The fix is to read the
    /// bookings here rather than to have booking place orders: an order placed
    /// at booking time would put unperformed work on the laboratory console,
    /// and would duplicate the moment the desk ordered the test properly.
    ///
    /// Which bookings qualify follows the catalogue rather than a list of
    /// names. A service is diagnostic when it names a test the clinic runs, or
    /// names a service line that is ordered rather than only billed — the
    /// Procedures board books plain "Ultrasound" that way. A consultation, an
    /// IUI, a certificate: none of those is a diagnostic record, and none of
    /// them appears.
    /// </summary>
    private async Task<List<LabHistoryRow>> BookedProcedureRows(int patientId, List<LabOrder> orders)
    {
        var bookings = await _db.Appointments
            .Where(a => a.PatientId == patientId && !a.IsArchived)
            .ToListAsync();

        if (bookings.Count == 0) return new List<LabHistoryRow>();

        var catalogue = await _db.LabTests
            .Select(t => new
            {
                t.Id,
                t.Name,
                t.Category.Department,
                CategoryName = t.Category.Name,
                HasParameters = t.Parameters.Count > 0
            })
            .ToListAsync();

        // Two tests may share a name across categories; the first is as good a
        // match as the catalogue can offer for a free-text service.
        var byTestName = catalogue
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var candidates = new List<BookedProcedure>();

        foreach (var booking in bookings)
        {
            if (DroppedBookingStatuses.Contains(booking.Status)) continue;

            var service = booking.Service?.Trim() ?? string.Empty;
            if (service.Length == 0) continue;

            int labTestId;
            string department, categoryName, testName, resultKind;

            if (byTestName.TryGetValue(service, out var test))
            {
                labTestId = test.Id;
                department = test.Department;
                categoryName = test.CategoryName;
                testName = test.Name;
                resultKind = test.HasParameters ? "parameters" : "narrative";
            }
            else if (ServiceCategories.DepartmentByCategory.TryGetValue(service, out var line))
            {
                // Booked against a whole service line rather than a named test:
                // which study it turns out to be is settled on the day.
                labTestId = 0;
                department = line;
                categoryName = service;
                testName = service;
                resultKind = "narrative";
            }
            else
            {
                continue;
            }

            candidates.Add(new BookedProcedure(booking, labTestId, department, new LabHistoryRow(
                booking.Id,
                "appointment",
                labTestId,
                booking.AppointmentCode,
                department,
                categoryName,
                testName,
                booking.Status,
                BookingStage(booking.Status),
                false,
                resultKind,
                booking.ScheduledAt,
                string.Empty)));
        }

        // A booking only stands in until the work is actually taken in. Each is
        // paired with the first order for the same work placed on or after the
        // day it was booked for, and an order can only answer for one booking —
        // so a repeat booking still shows, while the one already carried out
        // drops away rather than sitting in the chart beside its own result.
        var fulfilled = new HashSet<int>();
        var claimed = new HashSet<int>();

        foreach (var candidate in candidates.OrderBy(c => c.Booking.ScheduledAt))
        {
            var day = candidate.Booking.ScheduledAt.Date;
            var match = orders
                .Where(o =>
                    o.CancelledAt == null &&
                    !claimed.Contains(o.Id) &&
                    o.Visit.VisitDate.Date >= day &&
                    (candidate.LabTestId > 0
                        ? o.LabTestId == candidate.LabTestId
                        : o.LabTest.Category.Department == candidate.Department))
                .OrderBy(o => o.Visit.VisitDate)
                .ThenBy(o => o.Id)
                .FirstOrDefault();

            if (match is null) continue;

            claimed.Add(match.Id);
            fulfilled.Add(candidate.Booking.Id);
        }

        return candidates
            .Where(c => !fulfilled.Contains(c.Booking.Id))
            .Select(c => c.Row)
            .ToList();
    }

    /// <summary>A booking that resolved to diagnostic work, with the key it is matched on.</summary>
    private record BookedProcedure(
        Appointment Booking, int LabTestId, string Department, LabHistoryRow Row);

    /// <summary>
    /// Where a booking stands as a diagnostic record, which is not where it
    /// stands as an appointment. A procedure the desk has marked done still has
    /// no reading filed, so it never reports "Completed" here: the chart would
    /// be claiming a result nobody encoded.
    /// </summary>
    private static string BookingStage(string status) => status switch
    {
        "CheckedIn" or "InProgress" => "In Progress",
        "Completed" => "Awaiting Result",
        _ => "Pending"
    };

    private static string LabOrderCode(LabOrder o)
    {
        var prefix = o.LabTest.Category.Department switch
        {
            Departments.Imaging => "XR",
            Departments.Ultrasound => "US",
            Departments.HeartStation => "HS",
            _ => "LAB"
        };
        return $"{prefix}-{o.Visit.VisitDate:yyyyMMdd}-{o.Id:D4}";
    }
}

public record AllergyInput(string Substance, string? Severity, string? Reaction);
public record AllergyListRequest(List<AllergyInput>? Items);

public record MedicationInput(string Name, string? Dosage, string? Frequency, string? Notes);
public record MedicationListRequest(List<MedicationInput>? Items);

public record ConditionInput(string Condition, string? DiagnosedOn, string? Notes);
public record ConditionListRequest(List<ConditionInput>? Items);

public record SoapDiagnosisDto(string Description, string Icd10);
public record SoapNoteInput(
    string? Mode,
    string? Clinic,
    DateTime? NoteDate,
    string? ChiefComplaint,
    string? HistoryOfPresentIllness,
    string? ObjectiveRemarks,
    string? Assessment,
    string? Plan,
    List<SoapDiagnosisDto>? Diagnoses);

public record VitalsInput(
    DateTime? RecordedAt,
    string? RecordedBy,
    int? SystolicBp,
    int? DiastolicBp,
    int? HeartRate,
    int? RespiratoryRate,
    decimal? TemperatureC,
    decimal? WeightKg,
    decimal? HeightCm,
    int? OxygenSaturation,
    string? Notes);
