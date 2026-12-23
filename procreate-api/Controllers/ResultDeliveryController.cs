using System.Text;
using ProCreateApi.Data;
using ProCreateApi.Services.Billing;
using ProCreateApi.Models;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Email;
using ProCreateApi.Services.Pdf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace ProCreateApi.Controllers;

/// <summary>
/// Getting a patient's results to them — emailed, or printed to hand over.
///
/// Only released results can be sent. An unreleased result has not been read
/// by a doctor yet, and putting one in front of a patient is the hazard the
/// release step exists to prevent.
/// </summary>
[ApiController]
[Route("api/patients/{patientId:int}/result-delivery")]
public class ResultDeliveryController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IEmailSender _email;
    private readonly ClinicSettings _clinic;
    private readonly IWebHostEnvironment _env;
    private readonly ResultSheetPdf _pdf;

    public ResultDeliveryController(
        AppDbContext db, IEmailSender email, ClinicSettings clinic,
        IWebHostEnvironment env, ResultSheetPdf pdf)
    {
        _db = db;
        _email = email;
        _clinic = clinic;
        _env = env;
        _pdf = pdf;
    }

    public record SendRequest(
        List<int> LabOrderIds, List<int> DocumentIds, int DoctorId,
        bool IncludeSignature, string? ToAddress, string? Message,
        // When true, one result sheet per panel is attached instead of a single
        // combined sheet with everything on it.
        bool PerPanel = false);

    public record PackageRequest(
        List<int> LabOrderIds, List<int> DocumentIds, int DoctorId, bool IncludeSignature);

    // ----------------------------------------------------------
    // What can be attached
    // ----------------------------------------------------------

    /// <summary>Released lab results and uploaded files, for the picker.</summary>
    [HttpGet("available")]
    public async Task<IActionResult> GetAvailable(int patientId)
    {
        var patient = await _db.Patients.FindAsync(patientId);
        if (patient is null) return NotFound(new { message = "Patient not found." });

        // Which panels each test belongs to, so the picker can group released
        // results under their panels (a test may sit in several). Membership
        // comes from the panel definitions, not the order's snapshot, so the
        // grouping holds even for tests that were ordered individually.
        var panelsByTest = new Dictionary<int, List<string>>();
        var panels = await _db.TestPanels
            .Include(p => p.Items)
            .OrderBy(p => p.Name)
            .ToListAsync();
        foreach (var panel in panels)
            foreach (var item in panel.Items)
            {
                if (!panelsByTest.TryGetValue(item.LabTestId, out var names))
                    panelsByTest[item.LabTestId] = names = new List<string>();
                if (!names.Contains(panel.Name)) names.Add(panel.Name);
            }

        var released = await ReleasedOrdersQuery(patientId)
            .OrderByDescending(o => o.ReleasedAt)
            .Select(o => new
            {
                o.Id,
                o.LabTestId,
                label = o.LabTest.Name,
                department = o.LabTest.Category.Department,
                categoryName = o.LabTest.Category.Name,
                releasedAt = o.ReleasedAt,
                o.IsAbnormal,
                resultKind = o.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",
                // A released result can still owe money, if an administrator
                // waived the gate to let it be read. It cannot be sent or
                // printed until that is settled, so the picker is told which
                // ones those are rather than letting them be ticked and then
                // refusing the whole package.
                charged = o.ChargedAmount,
                paid = o.AmountPaid
            })
            .ToListAsync();

        var orders = released
            .Select(o => new
            {
                o.Id,
                o.label,
                o.department,
                o.categoryName,
                panelNames = panelsByTest.TryGetValue(o.LabTestId, out var pn)
                    ? pn
                    : new List<string>(),
                o.releasedAt,
                o.IsAbnormal,
                o.resultKind,
                balance = Math.Max(o.charged - o.paid, 0),
                settled = o.paid >= o.charged
            })
            .ToList();

        var documents = await _db.PatientDocuments
            .Where(d => d.PatientId == patientId)
            .OrderByDescending(d => d.ResultDate)
            .Select(d => new
            {
                d.Id,
                label = d.FileName,
                d.Department,
                d.SizeBytes,
                resultDate = d.ResultDate
            })
            .ToListAsync();

        return Ok(new
        {
            patient = new
            {
                patient.Id,
                patient.PatientCode,
                name = $"{patient.FirstName} {patient.LastName}".Trim(),
                patient.Email
            },
            labResults = orders,
            documents
        });
    }

    // ----------------------------------------------------------
    // Assembling
    // ----------------------------------------------------------

    /// <summary>
    /// The assembled sheet, for the preview and for printing. The same package
    /// is what gets rendered into an email body, so what is previewed is what
    /// is sent.
    /// </summary>
    [HttpPost("package")]
    public async Task<IActionResult> BuildPackage(int patientId, [FromBody] PackageRequest request)
    {
        var package = await AssembleAsync(patientId, request.LabOrderIds, request.DoctorId);
        if (package.Error is not null) return package.Error;

        return Ok(new
        {
            clinic = ClinicPayload(),
            package.Patient,
            package.Doctor,
            includeSignature = request.IncludeSignature,
            results = package.Results,
            documents = await DocumentSummariesAsync(patientId, request.DocumentIds),
            generatedAt = DateTime.Now
        });
    }

    // ----------------------------------------------------------
    // Delivering
    // ----------------------------------------------------------

    [HttpPost("send")]
    public async Task<IActionResult> Send(int patientId, [FromBody] SendRequest request)
    {
        var package = await AssembleAsync(patientId, request.LabOrderIds, request.DoctorId);
        if (package.Error is not null) return package.Error;

        // The address on the record wins over anything in the request. Results
        // are personal medical information, so where they go is a property of
        // the patient rather than of whoever pressed Send; a supplied address
        // would otherwise let one mistyped character disclose them. A patient
        // with nothing on file still needs somewhere to send to, so that case
        // falls back to what was given.
        var onFile = (package.PatientEntity!.Email ?? string.Empty).Trim();
        var address = onFile.Length > 0 ? onFile : (request.ToAddress ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(address))
            return BadRequest(new { message = "This patient has no email address on file. Enter one to send to." });

        if (!_email.IsConfigured)
        {
            return StatusCode(503, new
            {
                message = "Email is not set up yet. Add the clinic mail account under "
                        + "\"Email\" in appsettings.json, or use Print instead."
            });
        }

        var attachments = await LoadAttachmentsAsync(patientId, request.DocumentIds);
        var uploadedFileNames = attachments.Select(a => a.FileName).ToList();

        // The doctor's scanned signature, for the sheet.
        byte[]? signatureImage = null;
        if (request.IncludeSignature && package.Doctor!.HasSignature)
        {
            signatureImage = (await _db.Doctors
                .AsNoTracking()
                .Where(d => d.Id == request.DoctorId)
                .Select(d => d.SignatureImage)
                .FirstOrDefaultAsync());
        }

        // The result sheet itself travels as a PDF, so the emailed copy is the
        // same document as the printed one — watermark, letterhead, QR and all,
        // none of which an email body can carry.
        var medTech = package.Results.Select(r => r.ResultedBy).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
        var qrPng = GetPatientQrPng(package.Patient!.PatientCode);
        var code = package.Patient!.PatientCode;

        // One combined sheet, or one sheet per panel when requested.
        var sheetCount = 0;
        if (request.PerPanel)
        {
            var groups = package.Results
                .GroupBy(r =>
                    !string.IsNullOrWhiteSpace(r.PanelName) ? r.PanelName
                    : !string.IsNullOrWhiteSpace(r.CategoryName) ? r.CategoryName
                    : r.Department)
                .ToList();

            foreach (var group in groups)
            {
                var pdf = _pdf.Build(
                    _clinic, package.Patient!, package.Doctor!, group.ToList(),
                    medTech, request.IncludeSignature, qrPng, signatureImage);
                attachments.Add(new EmailAttachment(
                    $"Pro-Create Results - {code} - {SafeFileName(group.Key)}.pdf", "application/pdf", pdf));
                sheetCount++;
            }
        }
        else
        {
            var sheetPdf = _pdf.Build(
                _clinic, package.Patient!, package.Doctor!, package.Results,
                medTech, request.IncludeSignature, qrPng, signatureImage);
            attachments.Add(new EmailAttachment(
                $"Pro-Create Results - {code}.pdf", "application/pdf", sheetPdf));
            sheetCount = 1;
        }

        var body = RenderCoverNote(package.Patient!, request.Message, uploadedFileNames);

        var subject = $"Your results from Pro-Create — {DateTime.Now:d MMMM yyyy}";
        var outcome = await _email.SendAsync(address, subject, body, attachments);

        // Recorded either way: a failed attempt is part of the trail too.
        _db.ResultDeliveries.Add(new ResultDelivery
        {
            PatientId = patientId,
            DoctorId = request.DoctorId,
            Channel = "Email",
            SentTo = address,
            LabOrderIds = string.Join(",", request.LabOrderIds),
            DocumentIds = string.Join(",", request.DocumentIds ?? new List<int>()),
            IncludeSignature = request.IncludeSignature,
            Status = outcome.Sent ? "Sent" : "Failed",
            FailureReason = outcome.FailureReason,
            SentBy = User.Identity?.Name ?? string.Empty
        });

        await _db.SaveChangesAsync();

        if (!outcome.Sent)
            return StatusCode(502, new { message = $"The email could not be sent: {outcome.FailureReason}" });

        return Ok(new
        {
            message = $"Results sent to {address}.",
            sentTo = address,
            // The result sheet PDF(s) plus any uploaded documents.
            attachments = uploadedFileNames.Count + sheetCount
        });
    }

    /// <summary>Records that a printout was produced, so the trail matches.</summary>
    [HttpPost("print")]
    public async Task<IActionResult> RecordPrint(int patientId, [FromBody] PackageRequest request)
    {
        var package = await AssembleAsync(patientId, request.LabOrderIds, request.DoctorId);
        if (package.Error is not null) return package.Error;

        _db.ResultDeliveries.Add(new ResultDelivery
        {
            PatientId = patientId,
            DoctorId = request.DoctorId,
            Channel = "Print",
            LabOrderIds = string.Join(",", request.LabOrderIds),
            DocumentIds = string.Join(",", request.DocumentIds ?? new List<int>()),
            IncludeSignature = request.IncludeSignature,
            Status = "Printed",
            SentBy = User.Identity?.Name ?? string.Empty
        });

        await _db.SaveChangesAsync();
        return Ok(new { message = "Printout recorded." });
    }

    /// <summary>
    /// The clinic result sheet for a single lab order, as a PDF — the same
    /// letterhead layout (logo, QR, grouped table, signatures, watermark) the
    /// emailed and delivered copies use, so the lab print matches them. Absolute
    /// route so it sits under /api/lab rather than the patient prefix.
    /// </summary>
    [HttpGet("/api/lab/orders/{orderId:int}/result-sheet")]
    public async Task<IActionResult> SingleResultSheet(int orderId)
    {
        var order = await _db.LabOrders
            .Include(o => o.Visit).ThenInclude(v => v.Patient)
            .Include(o => o.Visit).ThenInclude(v => v.ReferringDoctor)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Include(o => o.Results).ThenInclude(r => r.TestParameter)
            .FirstOrDefaultAsync(o => o.Id == orderId);

        if (order is null) return NotFound(new { message = "Lab order not found." });

        // The official sheet exists only once the result is released, and
        // release is what checks the money. Serving it earlier handed out the
        // finished document — letterhead, QR and all — for work that had been
        // neither signed off nor paid for, with only the signature missing.
        if (order.ReleasedAt is null)
        {
            return Conflict(new
            {
                message = "That result has not been released yet, so there is no result sheet to print.",
                requiresRelease = true
            });
        }

        // An administrator can waive the payment to let a result be read. The
        // official sheet is a different thing: it is what the patient is
        // handed and what a third party relies on, so it waits for the money
        // whatever the waiver said.
        if (!PaymentAllocator.IsPaidFor(order))
        {
            return Conflict(new
            {
                message = $"{order.LabTest.Name} still owes "
                        + $"{PaymentAllocator.BalanceOf(order):N2}. "
                        + "Take the payment at the cashier before printing the sheet.",
                requiresPayment = true,
                balance = PaymentAllocator.BalanceOf(order)
            });
        }

        var patient = order.Visit.Patient;
        var patientDto = new DeliveryPatientDto(
            patient.Id, patient.PatientCode,
            $"{patient.FirstName} {patient.LastName}".Trim(),
            patient.Gender, patient.DateOfBirth,
            LabController.AgeOn(patient.DateOfBirth, DateTime.Today),
            patient.Email, patient.ContactNumber);

        // The referring doctor signs when one is linked; otherwise the sheet
        // carries just the referring name with no signature.
        var refDoc = order.Visit.ReferringDoctor;
        var doctorDto = refDoc is not null
            ? new DeliveryDoctorDto(
                refDoc.Id, $"Dr. {refDoc.FirstName} {refDoc.LastName}".Trim(),
                refDoc.Specialty, refDoc.PrcLicenseNumber,
                refDoc.SignatureImage != null && refDoc.SignatureImage.Length > 0)
            : new DeliveryDoctorDto(0, order.Visit.ReferringPhysician, "", "", false);

        var result = new DeliveryResultDto(
            order.Id, order.LabTest.Name, order.LabTest.Category.Department,
            order.LabTest.Category.Name, order.PanelName, order.LabTest.Specimen,
            order.LabTest.Method, order.CollectedAt, order.ReleasedAt,
            order.SpecimenBarcode, order.Visit.ReferringPhysician, order.IsAbnormal,
            order.NarrativeFindings, order.ResultedBy,
            order.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",
            order.LabTest.Parameters.Select(prm =>
            {
                var value = order.Results.FirstOrDefault(r => r.TestParameterId == prm.Id);
                return new DeliveryParameterDto(
                    prm.Name, prm.Unit, prm.ReferenceRange, value?.Value ?? "", value?.Flag ?? "",
                    prm.DisplayCategory);
            }).ToList(),
            order.BodyPartExamined, order.ClinicalData,
            order.Impressions, order.ReportRemarks,
            (await ImagesForAsync(new[] { order.Id })).GetValueOrDefault(order.Id));

        // Released by the time we get here, so the sheet is always the signed
        // one, matching the emailed and delivered copies exactly.
        const bool includeSignature = true;
        var qrPng = GetPatientQrPng(patient.PatientCode);

        var pdf = _pdf.Build(
            _clinic, patientDto, doctorDto, new List<DeliveryResultDto> { result },
            order.ResultedBy, includeSignature, qrPng,
            includeSignature ? refDoc?.SignatureImage : null);

        return File(pdf, "application/pdf", $"Pro-Create Result - {patient.PatientCode}.pdf");
    }

    /// <summary>What has already gone out for this patient.</summary>
    [HttpGet("history")]
    public async Task<IActionResult> GetHistory(int patientId)
    {
        var history = await _db.ResultDeliveries
            .Include(d => d.Doctor)
            .Where(d => d.PatientId == patientId)
            .OrderByDescending(d => d.CreatedAt)
            .Take(25)
            .Select(d => new
            {
                d.Id,
                d.Channel,
                d.SentTo,
                d.Status,
                d.FailureReason,
                doctorName = ("Dr. " + d.Doctor.FirstName + " " + d.Doctor.LastName).Trim(),
                d.SentBy,
                d.CreatedAt
            })
            .ToListAsync();

        return Ok(new { total = history.Count, data = history });
    }

    // ----------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------

    /// <summary>
    /// The scans filed against these orders, keyed by order. Fetched on its own
    /// rather than Include'd: the blobs are up to 10 MB each, and every other
    /// caller of the order query wants the row without them.
    /// </summary>
    private async Task<Dictionary<int, IReadOnlyList<DeliveryImageDto>>> ImagesForAsync(
        IEnumerable<int> orderIds)
    {
        var ids = orderIds.Distinct().ToList();
        if (ids.Count == 0) return new();

        var rows = await _db.LabOrderImages
            .Where(i => ids.Contains(i.LabOrderId))
            .OrderBy(i => i.UploadedAt).ThenBy(i => i.Id)
            .Select(i => new { i.LabOrderId, i.Caption, i.ContentType, i.Content })
            .ToListAsync();

        return rows
            .GroupBy(r => r.LabOrderId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<DeliveryImageDto>)g
                    .Select(r => new DeliveryImageDto(r.Caption, r.ContentType, r.Content))
                    .ToList());
    }

    private IQueryable<LabOrder> ReleasedOrdersQuery(int patientId) =>
        _db.LabOrders
            .Include(o => o.Visit)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Include(o => o.Results).ThenInclude(r => r.TestParameter)
            .Where(o => o.Visit.PatientId == patientId && o.Status == "Released");

    // Real types rather than anonymous ones: the email body is assembled by
    // hand from these, and `dynamic` let a wrong member name reach run time.
    public record DeliveryPatientDto(
        int Id, string PatientCode, string Name, string Gender,
        DateTime DateOfBirth, int Age, string Email, string ContactNumber);

    public record DeliveryDoctorDto(
        int Id, string Name, string Specialty, string PrcLicenseNumber, bool HasSignature);

    /// <summary>
    /// One reading on the sheet. <c>DisplayCategory</c> is the heading it is
    /// filed under within its test — a urinalysis is read in three parts, and
    /// the sheet sets them out under their own headings rather than as one
    /// list. Blank for a test whose readings need no dividing.
    /// </summary>
    public record DeliveryParameterDto(
        string ParameterName, string Unit, string Reference, string Value, string Flag,
        string DisplayCategory = "");

    /// <summary>One scan filed against a read study, carried into the sheet.</summary>
    public record DeliveryImageDto(string Caption, string ContentType, byte[] Content);

    public record DeliveryResultDto(
        int Id, string TestName, string Department, string CategoryName, string PanelName,
        string Specimen, string Method, DateTime? CollectedAt, DateTime? ReleasedAt,
        string SpecimenBarcode, string ReferringPhysician, bool IsAbnormal,
        string NarrativeFindings, string ResultedBy, string ResultKind,
        List<DeliveryParameterDto> Parameters,
        // Everything below belongs to a read study and stays empty for a
        // measured one. They trail the list because a positional record cannot
        // put a defaulted parameter before one without a default.
        string BodyPartExamined = "",
        string ClinicalData = "",
        string Impressions = "",
        string ReportRemarks = "",
        IReadOnlyList<DeliveryImageDto>? Images = null);

    /// <summary>The clinic letterhead, sent to the client so the sheet can print it.</summary>
    public record ClinicDto(
        string Name, string Tagline, string SubTagline,
        string DohLicenseNumber, string MobileNumber, string Email, string Website);

    private record Assembled(
        DeliveryPatientDto? Patient, DeliveryDoctorDto? Doctor, List<DeliveryResultDto> Results,
        Patient? PatientEntity, IActionResult? Error);

    /// <summary>
    /// Loads the patient, the signing doctor and the chosen results, refusing
    /// anything that does not belong to this patient or is not released.
    /// </summary>
    private async Task<Assembled> AssembleAsync(int patientId, List<int> labOrderIds, int doctorId)
    {
        var patient = await _db.Patients.FindAsync(patientId);
        if (patient is null)
            return Fail(NotFound(new { message = "Patient not found." }));

        var doctor = await _db.Doctors.FindAsync(doctorId);
        if (doctor is null)
            return Fail(BadRequest(new { message = "Select an attending doctor." }));

        var ids = labOrderIds ?? new List<int>();
        var orders = ids.Count == 0
            ? new List<LabOrder>()
            : await ReleasedOrdersQuery(patientId).Where(o => ids.Contains(o.Id)).ToListAsync();

        // Silently dropping one would mean sending a package short of what was
        // ticked, and nobody would notice until the patient asked.
        if (orders.Count != ids.Count)
        {
            return Fail(BadRequest(new
            {
                message = "One of the selected results is not released, or does not belong to this patient."
            }));
        }

        // Release is where the money is checked, but an administrator may
        // waive it and let a result out with a balance still on it. The
        // waiver covers the clinician reading the result; it does not cover
        // handing the patient the official sheet or mailing it to them. So
        // the money is checked again here, at the point the document leaves
        // the clinic.
        var unpaid = orders.Where(o => !PaymentAllocator.IsPaidFor(o)).ToList();
        if (unpaid.Count > 0)
        {
            return Fail(Conflict(new
            {
                message = unpaid.Count == 1
                    ? $"{unpaid[0].LabTest.Name} still owes "
                        + $"{PaymentAllocator.BalanceOf(unpaid[0]):N2}. "
                        + "Take the payment at the cashier before sending or printing it."
                    : $"{unpaid.Count} of the selected results have not been paid for. "
                        + "Take the payment at the cashier before sending or printing them.",
                requiresPayment = true,
                unpaidOrderIds = unpaid.Select(o => o.Id).ToList()
            }));
        }

        var images = await ImagesForAsync(orders.Select(o => o.Id));

        var results = orders
            .OrderByDescending(o => o.ReleasedAt)
            .Select(o => new DeliveryResultDto(
                o.Id,
                o.LabTest.Name,
                o.LabTest.Category.Department,
                o.LabTest.Category.Name,
                o.PanelName,
                o.LabTest.Specimen,
                o.LabTest.Method,
                o.CollectedAt,
                o.ReleasedAt,
                o.SpecimenBarcode,
                o.Visit.ReferringPhysician,
                o.IsAbnormal,
                o.NarrativeFindings,
                o.ResultedBy,
                o.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",
                o.LabTest.Parameters.Select(prm =>
                {
                    var value = o.Results.FirstOrDefault(r => r.TestParameterId == prm.Id);
                    return new DeliveryParameterDto(
                        prm.Name, prm.Unit, prm.ReferenceRange,
                        value?.Value ?? "", value?.Flag ?? "", prm.DisplayCategory);
                }).ToList(),
                o.BodyPartExamined, o.ClinicalData, o.Impressions, o.ReportRemarks,
                images.GetValueOrDefault(o.Id)))
            .ToList();

        var patientDto = new DeliveryPatientDto(
            patient.Id, patient.PatientCode,
            $"{patient.FirstName} {patient.LastName}".Trim(),
            patient.Gender, patient.DateOfBirth,
            LabController.AgeOn(patient.DateOfBirth, DateTime.Today),
            patient.Email, patient.ContactNumber);

        var doctorDto = new DeliveryDoctorDto(
            doctor.Id,
            $"Dr. {doctor.FirstName} {doctor.LastName}".Trim(),
            doctor.Specialty, doctor.PrcLicenseNumber,
            doctor.SignatureImage != null && doctor.SignatureImage.Length > 0);

        return new Assembled(patientDto, doctorDto, results, patient, null);
    }

    private static Assembled Fail(IActionResult error) =>
        new(null, null, new List<DeliveryResultDto>(), null, error);

    /// <summary>A panel name trimmed to something safe for an attachment filename.</summary>
    private static string SafeFileName(string name)
    {
        var cleaned = new string((name ?? "")
            .Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_')
            .ToArray()).Trim();
        return cleaned.Length == 0 ? "Results" : cleaned;
    }

    private ClinicDto ClinicPayload() => new(
        _clinic.Name, _clinic.Tagline, _clinic.SubTagline,
        _clinic.DohLicenseNumber, _clinic.MobileNumber, _clinic.Email, _clinic.Website);

    /// <summary>
    /// A QR of the patient code as PNG bytes — the same code the patient card
    /// carries, drawn on the sheet for staff to scan.
    /// </summary>
    private static byte[]? GetPatientQrPng(string patientCode)
    {
        if (string.IsNullOrWhiteSpace(patientCode)) return null;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(patientCode, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(20);
    }

    private async Task<List<object>> DocumentSummariesAsync(int patientId, List<int>? documentIds)
    {
        var ids = documentIds ?? new List<int>();
        if (ids.Count == 0) return new List<object>();

        return (await _db.PatientDocuments
            .Where(d => d.PatientId == patientId && ids.Contains(d.Id))
            .Select(d => new { d.Id, d.FileName, d.Department, d.SizeBytes, resultDate = d.ResultDate })
            .ToListAsync())
            .Cast<object>()
            .ToList();
    }

    private async Task<List<EmailAttachment>> LoadAttachmentsAsync(int patientId, List<int>? documentIds)
    {
        var ids = documentIds ?? new List<int>();
        if (ids.Count == 0) return new List<EmailAttachment>();

        // Scoped to the patient, so a stray id cannot pull another patient's file.
        var documents = await _db.PatientDocuments
            .Where(d => d.PatientId == patientId && ids.Contains(d.Id))
            .ToListAsync();

        return documents
            .Select(d => new EmailAttachment(d.FileName, d.ContentType, d.Content))
            .ToList();
    }

    /// <summary>
    /// The email body — a short cover note. The result sheet itself is the PDF
    /// attachment, which is the only way to carry the watermark and the exact
    /// printed layout, so the body just introduces it.
    /// </summary>
    private static string RenderCoverNote(
        DeliveryPatientDto patient, string? message, List<string> uploadedFileNames)
    {
        const string ink = "#1b1b16";
        const string muted = "#6b6b60";

        var html = new StringBuilder();
        html.Append($"<div style=\"font-family:Arial,Helvetica,sans-serif;color:{ink};max-width:560px;margin:0 auto;font-size:14px;line-height:1.6\">");
        html.Append("<p style=\"font-size:20px;font-weight:700;letter-spacing:3px;margin:0 0 2px\">PRO-CREATE</p>");
        html.Append($"<p style=\"margin:0 0 18px;color:{muted};font-size:12px\">Fertility and OB-GYN Clinic</p>");

        html.Append($"<p>Dear {Escape(patient.Name)},</p>");
        html.Append("<p>Your results are attached to this email as a PDF. Open it to view or print "
                  + "the full report, and discuss anything you are unsure about with your doctor.</p>");

        if (!string.IsNullOrWhiteSpace(message))
        {
            html.Append($"<div style=\"margin:16px 0;padding:12px 14px;background:#F0EBE1;border-radius:6px\">");
            html.Append($"<p style=\"margin:0;white-space:pre-wrap\">{Escape(message)}</p></div>");
        }

        if (uploadedFileNames.Count > 0)
        {
            html.Append($"<p style=\"font-size:13px;color:{muted}\">Also attached: "
                      + Escape(string.Join(", ", uploadedFileNames)) + "</p>");
        }

        html.Append($"<p style=\"margin-top:26px;font-size:12px;color:#9a9a8f\">"
                  + "This is an automated message — please do not reply to this email. "
                  + "It contains personal medical information; if it reached you in error, "
                  + "please delete it and let the clinic know.</p>");
        html.Append("</div>");
        return html.ToString();
    }

    /// <summary>The body is assembled by hand, so values have to be escaped.</summary>
    private static string Escape(string? value) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
