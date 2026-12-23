using ProCreateApi.Controllers;
using ProCreateApi.Services.Clinic;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Pdf.Event;
using iText.Kernel.Pdf.Extgstate;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;
using iText.IO.Font.Constants;
using Path = System.IO.Path;

namespace ProCreateApi.Services.Pdf;

/// <summary>
/// Renders a patient's result sheet to PDF, matching the printed and previewed
/// layout — letterhead, patient QR, a faint emblem watermark on every page,
/// results grouped into sections with out-of-range values flagged, and two
/// signatories. This is what an emailed result carries, because a mail body
/// cannot show a watermark and will not reliably lay a document out.
/// </summary>
public class ResultSheetPdf
{
    private readonly string _assetsPath;

    public ResultSheetPdf(IWebHostEnvironment env)
    {
        _assetsPath = Path.Combine(env.ContentRootPath, "Assets");
    }

    // Document colours, matching the on-screen sheet.
    private static readonly Color Ink = new DeviceRgb(0x1b, 0x1b, 0x16);
    private static readonly Color Muted = new DeviceRgb(0x6b, 0x6b, 0x60);
    private static readonly Color Rule = new DeviceRgb(0x1b, 0x3a, 0x5c);
    private static readonly Color Danger = new DeviceRgb(0xa7, 0x1d, 0x2a);

    /// <summary>The console's Low badge colour, so a low mark reads the same in print.</summary>
    private static readonly Color LowMark = new DeviceRgb(0x0f, 0x66, 0x74);

    public byte[] Build(
        ClinicSettings clinic,
        ResultDeliveryController.DeliveryPatientDto patient,
        ResultDeliveryController.DeliveryDoctorDto doctor,
        IReadOnlyList<ResultDeliveryController.DeliveryResultDto> results,
        string medTech,
        bool includeSignature,
        byte[]? qrPng,
        byte[]? signatureImage)
    {
        using var ms = new MemoryStream();
        using var writer = new PdfWriter(ms);
        using var pdf = new PdfDocument(writer);

        var regular = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        var italic = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_OBLIQUE);

        // The watermark is painted behind every page by an event handler.
        var emblemPath = Path.Combine(_assetsPath, "logo.png");
        if (File.Exists(emblemPath))
            pdf.AddEventHandler(PdfDocumentEvent.END_PAGE,
                new WatermarkHandler(ImageDataFactory.Create(emblemPath)));

        var doc = new Document(pdf, PageSize.A4);
        doc.SetMargins(32, 36, 32, 36);

        AddLetterhead(doc, clinic, regular, bold, qrPng);
        AddRule(doc);
        AddPatientBlock(doc, patient, results, regular, bold);
        AddRule(doc);

        // A measured test and a read study are different documents. The first
        // is a table of numbers against their reference ranges; the second is
        // an opinion, and squeezing it into a TEST/RESULT/UNIT/REF. RANGE row
        // left an ultrasound report reading as one very long cell. Parameters
        // decide which: a study with none of them is read, not measured.
        var measured = results.Where(r => r.Parameters.Count > 0).ToList();
        var studies = results.Where(r => r.Parameters.Count == 0).ToList();

        if (measured.Count > 0)
            AddSections(doc, measured, regular, bold);

        foreach (var study in studies)
            AddStudyReport(doc, study, regular, bold, italic);

        doc.Add(new Paragraph("- End of Report -")
            .SetFont(regular).SetFontSize(9).SetFontColor(Muted)
            .SetTextAlignment(TextAlignment.CENTER).SetMarginTop(14).SetMarginBottom(10));

        if (includeSignature)
            AddSignatures(doc, doctor, medTech, SignatoryRole(measured, studies),
                signatureImage, regular, bold);

        // A read study is one clinician's opinion of an image, and saying so
        // on the sheet is what keeps it from being treated as a diagnosis on
        // its own. A measured result needs no such line, so it only prints
        // when a study is actually on this sheet.
        if (studies.Count > 0)
            doc.Add(new Paragraph(ReadingDisclaimer)
                .SetFont(italic).SetFontSize(7.5f).SetFontColor(Muted)
                .SetTextAlignment(TextAlignment.JUSTIFIED)
                .SetMultipliedLeading(1.2f).SetMarginTop(16));

        doc.Add(new Paragraph("This is an electronically generated report.")
            .SetFont(italic).SetFontSize(8).SetFontColor(Muted)
            .SetTextAlignment(TextAlignment.CENTER).SetMarginTop(24)
            .SetBorderTop(new DashedBorder(Muted, 0.5f)).SetPaddingTop(8));

        doc.Close();
        return ms.ToArray();
    }

    /// <summary>
    /// The clinic's own letterhead: wordmark on the left, the licence and
    /// contact lines ranged right beside it, and the patient QR at the far
    /// right — the arrangement on the printed stationery this sheet stands in
    /// for. The three sit on one row rather than the contact lines running
    /// centred underneath, which left the head looking nothing like the paper.
    /// </summary>
    private void AddLetterhead(
        Document doc, ClinicSettings clinic, PdfFont regular, PdfFont bold, byte[]? qrPng)
    {
        var header = new Table(UnitValue.CreatePercentArray(new float[] { 50, 33, 17 }))
            .UseAllAvailableWidth();
        header.SetBorder(Border.NO_BORDER);

        var logoCell = new Cell().SetBorder(Border.NO_BORDER).SetPadding(0);
        var logoPath = Path.Combine(_assetsPath, "cropped-Pro-create-logo.jpg");
        if (File.Exists(logoPath))
        {
            var logo = new Image(ImageDataFactory.Create(logoPath));
            logo.SetWidth(UnitValue.CreatePercentValue(96));
            logoCell.Add(logo);
        }
        else
        {
            logoCell.Add(new Paragraph("PRO-CREATE").SetFont(bold).SetFontSize(26));
        }
        header.AddCell(logoCell);

        // Set against the middle of the wordmark, as on the stationery, rather
        // than hanging from the top of the row.
        var contactCell = new Cell().SetBorder(Border.NO_BORDER).SetPadding(0)
            .SetTextAlignment(TextAlignment.RIGHT)
            .SetVerticalAlignment(VerticalAlignment.MIDDLE);
        var contact = new List<string>();
        if (!string.IsNullOrWhiteSpace(clinic.DohLicenseNumber)) contact.Add($"DOH License No. {clinic.DohLicenseNumber}");
        if (!string.IsNullOrWhiteSpace(clinic.MobileNumber)) contact.Add($"Mobile No. {clinic.MobileNumber}");
        if (!string.IsNullOrWhiteSpace(clinic.Email)) contact.Add($"E-Mail Add. {clinic.Email}");
        if (contact.Count > 0)
            contactCell.Add(new Paragraph(string.Join("\n", contact))
                .SetFont(regular).SetFontSize(9).SetFontColor(Ink)
                .SetMultipliedLeading(1.35f).SetMarginRight(10));
        header.AddCell(contactCell);

        var qrCell = new Cell().SetBorder(Border.NO_BORDER)
            .SetTextAlignment(TextAlignment.RIGHT).SetPadding(0)
            .SetVerticalAlignment(VerticalAlignment.MIDDLE);
        if (qrPng is { Length: > 0 })
        {
            var qr = new Image(ImageDataFactory.Create(qrPng));
            qr.SetWidth(72);
            qrCell.Add(qr);
        }
        header.AddCell(qrCell);

        doc.Add(header);
    }

    private static void AddRule(Document doc)
    {
        // The double rule the sheet carries: a thick line over a thin one.
        var thick = new Table(1).UseAllAvailableWidth().SetMarginTop(8);
        thick.SetBorder(Border.NO_BORDER);
        thick.AddCell(new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetBorderTop(new SolidBorder(Rule, 2.5f))
            .SetBorderBottom(new SolidBorder(Rule, 0.75f))
            .SetHeight(3).SetPadding(0));
        doc.Add(thick);
    }

    private void AddPatientBlock(
        Document doc,
        ResultDeliveryController.DeliveryPatientDto patient,
        IReadOnlyList<ResultDeliveryController.DeliveryResultDto> results,
        PdfFont regular, PdfFont bold)
    {
        var collected = results.Where(r => r.CollectedAt.HasValue)
            .Select(r => r.CollectedAt!.Value).DefaultIfEmpty().Min();
        var released = results.Where(r => r.ReleasedAt.HasValue)
            .Select(r => r.ReleasedAt!.Value).DefaultIfEmpty().Max();
        var barcode = results.Select(r => r.SpecimenBarcode).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b)) ?? "";
        var referring = results.Select(r => r.ReferringPhysician).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "";

        var table = new Table(UnitValue.CreatePercentArray(new float[] { 40, 30, 30 }))
            .UseAllAvailableWidth().SetMarginTop(8);
        table.SetBorder(Border.NO_BORDER);

        Cell Col() => new Cell().SetBorder(Border.NO_BORDER).SetPadding(0).SetPaddingRight(8);

        Paragraph Field(string label, string value) =>
            new Paragraph()
                .Add(new Text(label + " ").SetFont(regular).SetFontColor(Muted))
                .Add(new Text(value).SetFont(bold).SetFontColor(Ink))
                .SetFontSize(9).SetMarginBottom(2).SetMultipliedLeading(1.15f);

        var c1 = Col();
        c1.Add(Field("Patient Name:", patient.Name));
        c1.Add(Field("Patient ID No:", patient.PatientCode));
        c1.Add(Field("Referring MD:", referring.Length > 0 ? referring : "—"));
        table.AddCell(c1);

        var c2 = Col();
        c2.Add(Field("Phone#:", string.IsNullOrWhiteSpace(patient.ContactNumber) ? "—" : patient.ContactNumber));
        c2.Add(Field("Age:", patient.Age.ToString()));
        c2.Add(Field("Birthdate:", patient.DateOfBirth.ToString("MMM d, yyyy")));
        c2.Add(Field("Gender:", string.IsNullOrWhiteSpace(patient.Gender) ? "—" : patient.Gender));
        table.AddCell(c2);

        var c3 = Col();
        c3.Add(Field("Collected:", collected == default ? "—" : collected.ToString("MMM d, yyyy")));
        c3.Add(Field("Release date:", released == default ? "—" : released.ToString("MMM d, yyyy")));
        c3.Add(Field("Barcode:", barcode.Length > 0 ? barcode : "—"));
        table.AddCell(c3);

        doc.Add(table);
    }

    /// <summary>
    /// Results are laid out one table per date, newest first. Within a date the
    /// tests are gathered under the panel they were ordered as (e.g. "Annual
    /// Physical Exam"), or their category when they were ordered on their own —
    /// so a panel's tests always sit together.
    /// </summary>
    /// <summary>How wide a scan is printed, in points: half the text column,
    /// less the cell padding, so two sit side by side.</summary>
    private const float ScanWidth = 236f;

    /// <summary>And how tall it may grow. A scan illustrates the findings; it
    /// is not the report, and it should not push the signatures off the page.</summary>
    private const float ScanMaxHeight = 190f;

    private const string ReadingDisclaimer =
        "The above mentioned report is subjective medical opinion only based on the objective " +
        "imaging findings and should be correlated with the clinical, biochemical, " +
        "microbiological and other parameters before it can be used as a basis for management.";

    /// <summary>
    /// A read study laid out as a radiology report: the study name, the region
    /// examined, the findings with the question they answer, the scans, the
    /// reader's impression and any remarks. Each piece is skipped when it is
    /// empty, so a heart-station strip with findings and nothing else prints
    /// as findings alone rather than a page of empty headings.
    /// </summary>
    private void AddStudyReport(
        Document doc,
        ResultDeliveryController.DeliveryResultDto study,
        PdfFont regular, PdfFont bold, PdfFont italic)
    {
        doc.Add(new Paragraph((study.TestName ?? "").ToUpperInvariant())
            .SetFont(bold).SetFontSize(12).SetFontColor(Rule)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginTop(16).SetMarginBottom(2)
            .SetBorderBottom(new SolidBorder(Rule, 1f)).SetPaddingBottom(4));

        var taken = study.ReleasedAt ?? study.CollectedAt;
        if (taken is not null)
            doc.Add(new Paragraph(taken.Value.ToString("MMMM d, yyyy h:mm tt"))
                .SetFont(regular).SetFontSize(8).SetFontColor(Muted)
                .SetTextAlignment(TextAlignment.CENTER).SetMarginTop(3).SetMarginBottom(0));

        if (!string.IsNullOrWhiteSpace(study.BodyPartExamined))
            doc.Add(new Paragraph()
                .Add(new Text("BODY PART EXAMINED: ").SetFont(bold))
                .Add(new Text(study.BodyPartExamined.Trim().ToUpperInvariant()).SetFont(regular))
                .SetFontSize(9).SetMarginTop(10).SetMarginBottom(0));

        var hasFindings = !string.IsNullOrWhiteSpace(study.NarrativeFindings);
        if (hasFindings || !string.IsNullOrWhiteSpace(study.ClinicalData))
        {
            AddStudyHeading(doc, "FINDINGS", bold);

            if (!string.IsNullOrWhiteSpace(study.ClinicalData))
                doc.Add(new Paragraph()
                    .Add(new Text("Clinical data: ").SetFont(bold))
                    .Add(new Text(study.ClinicalData.Trim()).SetFont(regular))
                    .SetFontSize(9).SetMultipliedLeading(1.3f).SetMarginBottom(6));

            if (hasFindings) AddNarrative(doc, study.NarrativeFindings, regular, bold);
        }

        AddStudyImages(doc, study, regular, italic);

        if (!string.IsNullOrWhiteSpace(study.Impressions))
        {
            AddStudyHeading(doc, "IMPRESSIONS", bold);
            AddNarrative(doc, study.Impressions, regular, bold);
        }

        if (!string.IsNullOrWhiteSpace(study.ReportRemarks))
        {
            AddStudyHeading(doc, "REMARKS", bold);
            AddNarrative(doc, study.ReportRemarks, regular, bold);
        }
    }

    private static void AddStudyHeading(Document doc, string text, PdfFont bold) =>
        doc.Add(new Paragraph(text)
            .SetFont(bold).SetFontSize(9.5f).SetFontColor(Rule)
            .SetMarginTop(12).SetMarginBottom(4)
            .SetBorderBottom(new SolidBorder(Muted, 0.5f)).SetPaddingBottom(2));

    /// <summary>
    /// Free text, printed as written. Blank lines separate paragraphs, and a
    /// line that opens with a short "Label:" is set in bold up to the colon -
    /// which is how a reader writes a study organ by organ, and what makes the
    /// wall of prose skimmable without asking them to type anything special.
    /// </summary>
    private void AddNarrative(Document doc, string text, PdfFont regular, PdfFont bold)
    {
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                doc.Add(new Paragraph(" ").SetFont(regular).SetFontSize(4).SetMargin(0));
                continue;
            }

            var para = new Paragraph()
                .SetFontSize(9).SetMultipliedLeading(1.35f)
                .SetTextAlignment(TextAlignment.JUSTIFIED)
                .SetMarginTop(0).SetMarginBottom(2);

            var label = LeadingLabel(line);
            if (label is null)
            {
                para.Add(new Text(line.Trim()).SetFont(regular));
            }
            else
            {
                para.Add(new Text(line.Substring(0, label.Length)).SetFont(bold));
                para.Add(new Text(line.Substring(label.Length).TrimStart().Length > 0
                    ? " " + line.Substring(label.Length).Trim()
                    : "").SetFont(regular));
            }

            doc.Add(para);
        }
    }

    /// <summary>
    /// The "Liver:" part of an organ line, including the colon, or null when
    /// the line does not open with one. Kept short and letters-only on purpose:
    /// a sentence that happens to contain a colon is not a heading.
    /// </summary>
    private static string? LeadingLabel(string line)
    {
        var trimmed = line.TrimStart();
        var colon = trimmed.IndexOf(':');
        if (colon <= 0 || colon > 42) return null;

        var label = trimmed.Substring(0, colon);
        if (!label.All(c => char.IsLetter(c) || c is ' ' or '-' or '/' or ',' or '\'' or '(' or ')'))
            return null;

        var lead = line.Length - trimmed.Length;
        return line.Substring(0, lead + colon + 1);
    }

    /// <summary>
    /// The scans themselves, two to a row so a pair of views sits side by side
    /// at a size worth looking at. An image the renderer cannot read is skipped
    /// rather than failing the sheet: a corrupt upload must not cost the
    /// patient a printable report.
    /// </summary>
    private void AddStudyImages(
        Document doc,
        ResultDeliveryController.DeliveryResultDto study,
        PdfFont regular, PdfFont italic)
    {
        var images = study.Images;
        if (images is null || images.Count == 0) return;

        var table = new Table(UnitValue.CreatePercentArray(new float[] { 50, 50 }))
            .UseAllAvailableWidth().SetMarginTop(10);
        table.SetBorder(Border.NO_BORDER);

        var added = 0;
        foreach (var scan in images)
        {
            Image? picture;
            try
            {
                var data = ImageDataFactory.Create(scan.Content);

                // Sized by hand rather than left to auto-scale, which fits the
                // width and lets the height fall where it may: a portrait scan
                // then ate most of a page and pushed the signatures onto a
                // second one that held nothing else. Whichever side binds
                // first wins, so the aspect ratio is kept either way.
                var ratio = data.GetHeight() / Math.Max(data.GetWidth(), 1f);
                if (ScanWidth * ratio > ScanMaxHeight)
                    picture = new Image(data).SetHeight(ScanMaxHeight).SetWidth(ScanMaxHeight / ratio);
                else
                    picture = new Image(data).SetWidth(ScanWidth).SetHeight(ScanWidth * ratio);

                picture.SetHorizontalAlignment(HorizontalAlignment.CENTER);
            }
            catch
            {
                continue;
            }

            var cell = new Cell().SetBorder(Border.NO_BORDER).SetPadding(4);
            cell.Add(picture);

            if (!string.IsNullOrWhiteSpace(scan.Caption))
                cell.Add(new Paragraph(scan.Caption.Trim())
                    .SetFont(italic).SetFontSize(8).SetFontColor(Muted)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SetMarginTop(3).SetMarginBottom(0));

            table.AddCell(cell);
            added++;
        }

        if (added == 0) return;

        // A lone image on the last row would otherwise stretch across both
        // columns and come out twice the size of the others.
        if (added % 2 == 1)
            table.AddCell(new Cell().SetBorder(Border.NO_BORDER));

        doc.Add(table);
    }

    private void AddSections(
        Document doc,
        IReadOnlyList<ResultDeliveryController.DeliveryResultDto> results,
        PdfFont regular, PdfFont bold)
    {
        var byDate = results
            .GroupBy(r => (r.ReleasedAt ?? r.CollectedAt ?? DateTime.Today).Date)
            .OrderByDescending(g => g.Key);

        foreach (var dateGroup in byDate)
        {
            // No date heading over the table. The clinic asked for it off the
            // sheet, and nothing is lost by that: the header block above
            // already gives the dates that matter to whoever reads the result
            // — when the specimen was collected and when it was released —
            // and a third date over the readings only invited the question of
            // which one it was. The grouping itself stays, so a sheet
            // covering more than one day still lays its days out in order,
            // newest first; the margin below is what keeps them apart now the
            // heading is not there to do it.
            var table = new Table(UnitValue.CreatePercentArray(new float[] { 40, 18, 14, 28 }))
                .UseAllAvailableWidth()
                .SetMarginTop(16);
            table.SetBorder(Border.NO_BORDER);

            foreach (var h in new[] { "TEST", "RESULT", "UNIT", "REF. RANGE" })
                table.AddHeaderCell(new Cell()
                    .Add(new Paragraph(h).SetFont(bold).SetFontSize(9))
                    .SetBorder(Border.NO_BORDER)
                    .SetBorderBottom(new SolidBorder(Ink, 1f))
                    .SetPadding(3));

            // Panel (or category) groupings within the date, in first-seen order.
            var order = new List<string>();
            var byGroup = new Dictionary<string, List<ResultDeliveryController.DeliveryResultDto>>();
            foreach (var r in dateGroup)
            {
                var groupName = (
                    !string.IsNullOrWhiteSpace(r.PanelName) ? r.PanelName
                    : !string.IsNullOrWhiteSpace(r.CategoryName) ? r.CategoryName
                    : r.Department).ToUpperInvariant();
                if (!byGroup.ContainsKey(groupName)) { byGroup[groupName] = new(); order.Add(groupName); }
                byGroup[groupName].Add(r);
            }

            foreach (var groupName in order)
            {
                // Centred, along with the test name under it. These two are
                // the headings of the sheet — the department or panel, then
                // the test — and centring them is what the clinic asked for:
                // it sets them apart from the readings, which stay left
                // against the column they belong to.
                table.AddCell(new Cell(1, 4)
                    .Add(new Paragraph(groupName).SetFont(bold).SetFontSize(10).SetFontColor(Rule)
                        .SetTextAlignment(TextAlignment.CENTER))
                    .SetBorder(Border.NO_BORDER).SetPaddingTop(10).SetPaddingBottom(2));

                foreach (var result in byGroup[groupName])
                    AddResultRows(table, result, regular, bold);
            }

            doc.Add(table);
        }
    }

    /// <summary>Renders one test: its name, any narrative, then its parameter rows.</summary>
    private void AddResultRows(
        Table table, ResultDeliveryController.DeliveryResultDto result, PdfFont regular, PdfFont bold)
    {
        table.AddCell(GroupCell(result.TestName, bold));

        if (!string.IsNullOrWhiteSpace(result.NarrativeFindings))
            table.AddCell(new Cell(1, 4)
                .Add(new Paragraph(result.NarrativeFindings)
                    .SetFont(regular).SetFontSize(9).SetMultipliedLeading(1.3f))
                .SetBorder(Border.NO_BORDER).SetPaddingLeft(14).SetPaddingBottom(4));

        // The readings, under their display categories where the test has
        // them. The heading is written when it changes rather than by
        // regrouping the list, so the order the clinic put its parameters in
        // is the order they print in — a urinalysis reads Macroscopic, then
        // Chemical, then Microscopic because that is how it was set up, and
        // sorting by heading would quietly decide otherwise.
        var currentCategory = string.Empty;

        foreach (var p in result.Parameters)
        {
            var category = (p.DisplayCategory ?? string.Empty).Trim();
            if (category.Length > 0 && !category.Equals(currentCategory, StringComparison.OrdinalIgnoreCase))
            {
                table.AddCell(new Cell(1, 4)
                    .Add(new Paragraph(category).SetFont(bold).SetFontSize(8.5f).SetFontColor(Muted))
                    .SetBorder(Border.NO_BORDER)
                    .SetPaddingTop(6).SetPaddingBottom(1).SetPaddingLeft(14));
            }
            currentCategory = category;

            var (mark, abnormal) = FlagMark(p.Flag);

            table.AddCell(Body(p.ParameterName, regular).SetPaddingLeft(14));

            var value = new Paragraph().SetFontSize(9).SetMultipliedLeading(1.15f);
            if (mark.Length > 0) value.Add(new Text(mark + " ").SetFont(bold).SetFontColor(Danger));
            value.Add(new Text(p.Value ?? "").SetFont(abnormal ? bold : regular)
                .SetFontColor(abnormal ? Danger : Ink));
            table.AddCell(new Cell().Add(value).SetBorder(Border.NO_BORDER).SetPadding(2));

            table.AddCell(Body(p.Unit, regular).SetFontColor(Muted));
            table.AddCell(RefCell(p.Reference, regular));
        }
    }

    /// <summary>The test's own name, over its readings. Centred, as the heading it is.</summary>
    private static Cell GroupCell(string name, PdfFont bold) =>
        new Cell(1, 4)
            .Add(new Paragraph((name ?? "").ToUpperInvariant()).SetFont(bold).SetFontSize(9)
                .SetTextAlignment(TextAlignment.CENTER))
            .SetBorder(Border.NO_BORDER).SetPaddingTop(8).SetPaddingBottom(1);

    private static Cell Body(string? text, PdfFont font) =>
        new Cell()
            .Add(new Paragraph(text ?? "").SetFont(font).SetFontSize(9).SetMultipliedLeading(1.15f))
            .SetBorder(Border.NO_BORDER).SetPadding(2);

    private static Cell RefCell(string? reference, PdfFont font)
    {
        var cell = new Cell().SetBorder(Border.NO_BORDER).SetPadding(2);
        var lines = (reference ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            cell.Add(new Paragraph("—").SetFont(font).SetFontSize(9).SetFontColor(Muted));
        }
        else
        {
            foreach (var line in lines)
                cell.Add(new Paragraph(line).SetFont(font).SetFontSize(8.5f).SetFontColor(Muted).SetMultipliedLeading(1.1f));
        }
        return cell;
    }

    /// <summary>
    /// What to call whoever signed the readings on this sheet. A measured test
    /// is run by a medical technologist; a study is read by a physician, and
    /// labelling a radiologist's signature "Medical Technologist" misstates who
    /// stood behind the opinion. A sheet carrying both keeps the technologist's
    /// title, because that is the work the left-hand signature covers on it.
    /// </summary>
    private static string SignatoryRole(
        IReadOnlyCollection<ResultDeliveryController.DeliveryResultDto> measured,
        IReadOnlyCollection<ResultDeliveryController.DeliveryResultDto> studies) =>
        measured.Count == 0 && studies.Count > 0 ? "Reading Physician" : "Medical Technologist";

    private void AddSignatures(
        Document doc,
        ResultDeliveryController.DeliveryDoctorDto doctor,
        string medTech, string signatoryRole, byte[]? signatureImage,
        PdfFont regular, PdfFont bold)
    {
        var table = new Table(UnitValue.CreatePercentArray(new float[] { 50, 50 }))
            .UseAllAvailableWidth().SetMarginTop(36);
        table.SetBorder(Border.NO_BORDER);

        // Left — med-tech, an empty signature slot then a ruled name.
        var left = new Cell().SetBorder(Border.NO_BORDER)
            .SetTextAlignment(TextAlignment.CENTER).SetPaddingTop(46);
        left.Add(new Paragraph(string.IsNullOrWhiteSpace(medTech) ? "—" : medTech)
            .SetFont(bold).SetFontSize(9.5f)
            .SetBorderTop(new SolidBorder(Ink, 0.75f)).SetPaddingTop(4)
            .SetMarginLeft(20).SetMarginRight(20));
        left.Add(new Paragraph(signatoryRole).SetFont(regular).SetFontSize(8.5f).SetFontColor(Muted));
        table.AddCell(left);

        // Right — signing doctor, scanned signature above the rule.
        var right = new Cell().SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.CENTER);
        if (signatureImage is { Length: > 0 })
        {
            try
            {
                var sig = new Image(ImageDataFactory.Create(signatureImage));
                sig.SetAutoScaleHeight(true).SetHeight(44)
                    .SetHorizontalAlignment(HorizontalAlignment.CENTER);
                right.Add(sig);
            }
            catch
            {
                right.SetPaddingTop(46);
            }
        }
        else
        {
            right.SetPaddingTop(46);
        }
        right.Add(new Paragraph(doctor.Name).SetFont(bold).SetFontSize(9.5f)
            .SetBorderTop(new SolidBorder(Ink, 0.75f)).SetPaddingTop(4)
            .SetMarginLeft(20).SetMarginRight(20));
        if (!string.IsNullOrWhiteSpace(doctor.Specialty))
            right.Add(new Paragraph(doctor.Specialty).SetFont(regular).SetFontSize(8.5f).SetFontColor(Muted));
        if (!string.IsNullOrWhiteSpace(doctor.PrcLicenseNumber))
            right.Add(new Paragraph($"PRC No. {doctor.PrcLicenseNumber}").SetFont(regular).SetFontSize(8.5f).SetFontColor(Muted));
        table.AddCell(right);

        doc.Add(table);
    }

    // ------------------------------------------------------------
    // One test over time
    // ------------------------------------------------------------

    /// <summary>
    /// A comparison of one test's past readings for one patient, on the same
    /// letterhead as a result sheet so it files with them.
    ///
    /// It carries no signature block. A result sheet is a released finding and
    /// is signed for; this is a look back over findings that were each signed
    /// for already, and putting a signature line on it would claim an approval
    /// nobody gave.
    /// </summary>
    public byte[] BuildHistory(
        ClinicSettings clinic,
        ResultDeliveryController.DeliveryPatientDto patient,
        HistorySheet sheet,
        string printedBy,
        byte[]? qrPng)
    {
        using var ms = new MemoryStream();
        using var writer = new PdfWriter(ms);
        using var pdf = new PdfDocument(writer);

        var regular = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        var italic = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_OBLIQUE);
        // Carried only for the high and low arrows; WinAnsi has no glyph for them.
        var symbol = PdfFontFactory.CreateFont(StandardFonts.SYMBOL);

        var emblemPath = Path.Combine(_assetsPath, "logo.png");
        if (File.Exists(emblemPath))
            pdf.AddEventHandler(PdfDocumentEvent.END_PAGE,
                new WatermarkHandler(ImageDataFactory.Create(emblemPath)));

        // A reading is a column now, so width is what runs out first. Past four
        // of them the page turns on its side; past what even that carries, the
        // comparison is cut into further tables rather than squeezed until the
        // figures touch.
        // Only a grid runs out of width. Write-ups are prose down the page, and
        // turning those on their side would only make the lines harder to read.
        var landscape = sheet.Parameters.Count > 0 && sheet.Columns.Count > 4;

        var doc = new Document(pdf, landscape ? PageSize.A4.Rotate() : PageSize.A4);
        doc.SetMargins(32, 36, 32, 36);

        AddLetterhead(doc, clinic, regular, bold, qrPng);
        AddRule(doc);
        AddHistoryPatientBlock(doc, patient, sheet, printedBy, regular, bold);
        AddRule(doc);

        doc.Add(new Paragraph($"{sheet.TestName} — Result History")
            .SetFont(bold).SetFontSize(13).SetFontColor(Rule)
            .SetMarginTop(14).SetMarginBottom(1));

        var subtitle = string.Join("  |  ", new[]
            {
                sheet.CategoryName, sheet.Department,
                sheet.TestCode.Length > 0 ? $"Code {sheet.TestCode}" : ""
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (subtitle.Length > 0)
            doc.Add(new Paragraph(subtitle)
                .SetFont(regular).SetFontSize(9).SetFontColor(Muted).SetMarginBottom(4));

        if (sheet.Columns.Count == 0)
        {
            doc.Add(new Paragraph("No readings were selected for comparison.")
                .SetFont(italic).SetFontSize(9.5f).SetFontColor(Muted).SetMarginTop(12));
        }
        else if (sheet.Parameters.Count > 0)
        {
            AddHistoryMatrix(doc, sheet, landscape, regular, bold, italic, symbol);
        }
        else
        {
            foreach (var entry in sheet.Narratives)
                AddHistoryNarrative(doc, entry, regular, bold);
        }

        doc.Add(new Paragraph("- End of History -")
            .SetFont(regular).SetFontSize(9).SetFontColor(Muted)
            .SetTextAlignment(TextAlignment.CENTER).SetMarginTop(16).SetMarginBottom(6));

        doc.Add(new Paragraph(
                "Comparison of previously released results. This is an electronically generated report.")
            .SetFont(italic).SetFontSize(8).SetFontColor(Muted)
            .SetTextAlignment(TextAlignment.CENTER).SetMarginTop(20)
            .SetBorderTop(new DashedBorder(Muted, 0.5f)).SetPaddingTop(8));

        doc.Close();
        return ms.ToArray();
    }

    private void AddHistoryPatientBlock(
        Document doc,
        ResultDeliveryController.DeliveryPatientDto patient,
        HistorySheet sheet,
        string printedBy,
        PdfFont regular, PdfFont bold)
    {
        var table = new Table(UnitValue.CreatePercentArray(new float[] { 40, 30, 30 }))
            .UseAllAvailableWidth().SetMarginTop(8);
        table.SetBorder(Border.NO_BORDER);

        Cell Col() => new Cell().SetBorder(Border.NO_BORDER).SetPadding(0).SetPaddingRight(8);

        Paragraph Field(string label, string value) =>
            new Paragraph()
                .Add(new Text(label + " ").SetFont(regular).SetFontColor(Muted))
                .Add(new Text(value).SetFont(bold).SetFontColor(Ink))
                .SetFontSize(9).SetMarginBottom(2).SetMultipliedLeading(1.15f);

        var c1 = Col();
        c1.Add(Field("Patient Name:", patient.Name));
        c1.Add(Field("Patient ID No:", patient.PatientCode));
        c1.Add(Field("Test:", sheet.TestName));
        table.AddCell(c1);

        var c2 = Col();
        c2.Add(Field("Age:", patient.Age.ToString()));
        c2.Add(Field("Birthdate:", patient.DateOfBirth.ToString("MMM d, yyyy")));
        c2.Add(Field("Gender:", string.IsNullOrWhiteSpace(patient.Gender) ? "—" : patient.Gender));
        table.AddCell(c2);

        // The span is stated so a reader knows what the sheet does and does not
        // cover: it is a selection of dates, not necessarily every one on file.
        var oldest = sheet.Columns.Count > 0 ? sheet.Columns[^1].Date : (DateTime?)null;
        var newest = sheet.Columns.Count > 0 ? sheet.Columns[0].Date : (DateTime?)null;
        var c3 = Col();
        c3.Add(Field("Readings compared:", sheet.Columns.Count.ToString()));
        c3.Add(Field("Covering:", oldest is null
            ? "—"
            : $"{oldest:MMM d, yyyy} to {newest:MMM d, yyyy}"));
        c3.Add(Field("Printed:", DateTime.Now.ToString("MMM d, yyyy h:mm tt")));
        if (!string.IsNullOrWhiteSpace(printedBy)) c3.Add(Field("Printed by:", printedBy));
        table.AddCell(c3);

        doc.Add(table);
    }

    /// <summary>
    /// The comparison as the screen draws it: a parameter to a row, a compared
    /// reading to a column, with the record id under each date because two
    /// readings can share a day and only the id says which column is which.
    ///
    /// Columns are what multiply here, so the sheet is cut by them. Only as
    /// many readings go on one table as the page carries at a legible size and
    /// the rest follow underneath, each table repeating the parameter and its
    /// reference range. One table squeezed to fit whatever was ticked would
    /// turn a dozen readings into a wall of clipped figures.
    /// </summary>
    private void AddHistoryMatrix(
        Document doc, HistorySheet sheet, bool landscape,
        PdfFont regular, PdfFont bold, PdfFont italic, PdfFont symbol)
    {
        var perTable = landscape ? 8 : 4;
        var total = sheet.Columns.Count;

        for (var start = 0; start < total; start += perTable)
        {
            var take = Math.Min(perTable, total - start);
            var columns = sheet.Columns.Skip(start).Take(take).ToList();

            // Only worth saying when there is more than one table to tell apart.
            if (total > perTable)
                doc.Add(new Paragraph(
                        $"Readings {start + 1}-{start + take} of {total}"
                        + $"   ({columns[^1].Date:MMM d, yyyy} to {columns[0].Date:MMM d, yyyy})")
                    .SetFont(italic).SetFontSize(8).SetFontColor(Muted)
                    .SetMarginTop(start == 0 ? 12 : 18).SetMarginBottom(0));

            AddHistoryTable(doc, sheet, start, take, columns, regular, bold, symbol);
        }
    }

    /// <summary>
    /// One table of the grid. The header row is a real header, so it is
    /// reprinted at the top of every page a long panel runs onto.
    /// </summary>
    private void AddHistoryTable(
        Document doc, HistorySheet sheet, int start, int take,
        IReadOnlyList<HistoryColumn> columns, PdfFont regular, PdfFont bold, PdfFont symbol)
    {
        // The two fixed columns give up width as readings are added, so the
        // readings themselves keep a usable share of the page however many
        // were ticked.
        var nameWidth = take <= 3 ? 26f : take <= 5 ? 22f : 18f;
        var refWidth = take <= 3 ? 18f : take <= 5 ? 15f : 12f;
        var each = (100f - nameWidth - refWidth) / take;

        var widths = new float[take + 2];
        widths[0] = nameWidth;
        widths[1] = refWidth;
        for (var i = 0; i < take; i++) widths[i + 2] = each;

        var size = take <= 5 ? 9f : 8f;

        var table = new Table(UnitValue.CreatePercentArray(widths)).UseAllAvailableWidth();
        table.SetBorder(Border.NO_BORDER);
        table.SetMarginTop(8);

        Cell Head() => new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetBorderBottom(new SolidBorder(Ink, 1f))
            .SetPadding(3);

        table.AddHeaderCell(Head()
            .Add(new Paragraph("PARAMETER").SetFont(bold).SetFontSize(size - 0.5f)));
        table.AddHeaderCell(Head()
            .Add(new Paragraph("REF. RANGE").SetFont(bold).SetFontSize(size - 0.5f)));

        foreach (var column in columns)
        {
            var head = Head().SetKeepTogether(true);
            head.Add(new Paragraph(column.Date.ToString("MMM d, yyyy"))
                .SetFont(bold).SetFontSize(size - 0.5f).SetMultipliedLeading(1.1f));
            head.Add(new Paragraph(column.OrderCode)
                .SetFont(regular).SetFontSize(size - 2f).SetFontColor(Muted).SetMultipliedLeading(1.1f));
            table.AddHeaderCell(head);
        }

        foreach (var row in sheet.Parameters)
        {
            // The unit belongs to the parameter, not to each figure under it,
            // which is what lets a reading of "Hemolysed" sit in the same row
            // as one of 270 without either reading wrongly.
            var name = new Cell().SetBorder(Border.NO_BORDER).SetPadding(2).SetKeepTogether(true);
            name.Add(new Paragraph(row.Name)
                .SetFont(bold).SetFontSize(size).SetMultipliedLeading(1.1f));
            if (!string.IsNullOrWhiteSpace(row.Unit))
                name.Add(new Paragraph(row.Unit)
                    .SetFont(regular).SetFontSize(size - 2f).SetFontColor(Muted)
                    .SetMultipliedLeading(1.1f));
            table.AddCell(name);

            table.AddCell(new Cell()
                .Add(new Paragraph(string.IsNullOrWhiteSpace(row.ReferenceRange)
                        ? "—"
                        : row.ReferenceRange)
                    .SetFont(regular).SetFontSize(size - 0.5f).SetFontColor(Muted)
                    .SetMultipliedLeading(1.15f))
                .SetBorder(Border.NO_BORDER).SetPadding(2));

            for (var i = 0; i < take; i++)
                table.AddCell(ReadingCell(
                    start + i < row.Cells.Count ? row.Cells[start + i] : null,
                    size, regular, bold, symbol));
        }

        doc.Add(table);
    }

    /// <summary>
    /// One reading in the grid: the figure, and under it what the laboratory
    /// flagged it as. An out-of-range figure is set bold and red so the eye
    /// finds it along a row of a dozen dates without reading every word.
    /// </summary>
    private static Cell ReadingCell(
        HistoryCell? cell, float size, PdfFont regular, PdfFont bold, PdfFont symbol)
    {
        var body = new Cell().SetBorder(Border.NO_BORDER).SetPadding(2).SetKeepTogether(true);

        if (cell is null)
        {
            body.Add(new Paragraph("—").SetFont(regular).SetFontSize(size).SetFontColor(Muted));
            return body;
        }

        var abnormal = IsAbnormal(cell.Flag);

        // The arrow leads the figure, with a space between them so the two
        // never touch however narrow the column gets. Its direction carries
        // the meaning on its own, which is what keeps the sheet readable off a
        // black-and-white printer where the red and the blue come out grey.
        var value = new Paragraph().SetFontSize(size).SetMultipliedLeading(1.1f);
        var mark = RangeMark(cell.RangeStatus);
        if (mark.Length > 0)
            value.Add(new Text(mark + " ")
                .SetFont(symbol)
                .SetFontColor(cell.RangeStatus == "Low" ? LowMark : Danger));

        value.Add(new Text(string.IsNullOrWhiteSpace(cell.Value) ? "—" : cell.Value)
            .SetFont(abnormal ? bold : regular)
            .SetFontColor(abnormal ? Danger : Ink));
        body.Add(value);

        body.Add(new Paragraph(string.IsNullOrWhiteSpace(cell.Flag) ? "Recorded" : cell.Flag)
            .SetFont(regular).SetFontSize(size - 2f)
            .SetFontColor(abnormal ? Danger : Muted).SetMultipliedLeading(1.1f));

        return body;
    }

    /// <summary>
    /// The arrow for a reading's standing against its range, or nothing where
    /// it is in range or there was no range to judge it by.
    ///
    /// These are Symbol's own character codes for arrowup and arrowdown, not
    /// the Unicode arrows. Symbol is a font-specific encoding: the byte is the
    /// glyph, and asking it for U+2191 gets nothing — Helvetica and Symbol
    /// alike drop a character they have no code for without a word about it,
    /// which would leave the mark quietly missing from the printed sheet.
    /// Paired with <see cref="StandardFonts.SYMBOL"/> and nothing else.
    /// </summary>
    private const string ArrowUp = "­";
    private const string ArrowDown = "¯";

    private static string RangeMark(string? rangeStatus) => rangeStatus switch
    {
        "High" => ArrowUp,
        "Low" => ArrowDown,
        _ => string.Empty
    };

    /// <summary>One write-up, for studies that are read rather than measured.</summary>
    private void AddHistoryNarrative(
        Document doc, HistoryNarrative entry, PdfFont regular, PdfFont bold)
    {
        var head = new Paragraph()
            .Add(new Text(entry.Date.ToString("MMM d, yyyy")).SetFont(bold).SetFontSize(10).SetFontColor(Rule))
            .Add(new Text("   " + entry.OrderCode).SetFont(regular).SetFontSize(8).SetFontColor(Muted))
            .Add(new Text("   " + (entry.IsAbnormal ? "Abnormal" : "Normal"))
                .SetFont(bold).SetFontSize(9)
                .SetFontColor(entry.IsAbnormal ? Danger : Ink));
        doc.Add(head.SetMarginTop(14).SetMarginBottom(2)
            .SetBorderBottom(new SolidBorder(Rule, 1f)).SetPaddingBottom(3));

        doc.Add(new Paragraph(string.IsNullOrWhiteSpace(entry.Findings)
                ? "No findings were written up."
                : entry.Findings)
            .SetFont(regular).SetFontSize(9).SetMultipliedLeading(1.35f).SetMarginTop(5));

        if (!string.IsNullOrWhiteSpace(entry.ResultedBy))
            doc.Add(new Paragraph($"Read by {entry.ResultedBy}")
                .SetFont(regular).SetFontSize(8).SetFontColor(Muted).SetMarginTop(3));
    }

    private static bool IsAbnormal(string? flag)
    {
        var f = (flag ?? "").Trim();
        return f.Length > 0 && f is not ("N" or "Normal");
    }

    /// <summary>▲ for a high value, ▼ for a low one; nothing when in range.</summary>
    private static (string Mark, bool Abnormal) FlagMark(string? flag)
    {
        var f = (flag ?? "").Trim();
        if (f.Length == 0 || f is "N" or "Normal") return ("", false);
        var first = char.ToUpperInvariant(f[0]);
        if (first == 'L') return ("▼", true);
        return ("▲", true);
    }

    /// <summary>Paints the faint emblem behind the content on every page.</summary>
    private sealed class WatermarkHandler : AbstractPdfDocumentEventHandler
    {
        private readonly ImageData _emblem;
        public WatermarkHandler(ImageData emblem) => _emblem = emblem;

        protected override void OnAcceptedEvent(AbstractPdfDocumentEvent @event)
        {
            if (@event is not PdfDocumentEvent docEvent) return;
            var page = docEvent.GetPage();
            var size = page.GetPageSize();

            var canvas = new PdfCanvas(page.NewContentStreamBefore(), page.GetResources(), docEvent.GetDocument());
            canvas.SaveState();
            var gs = new PdfExtGState().SetFillOpacity(0.06f);
            canvas.SetExtGState(gs);

            var width = size.GetWidth() * 0.6f;
            var height = width * _emblem.GetHeight() / _emblem.GetWidth();
            var x = (size.GetWidth() - width) / 2;
            var y = (size.GetHeight() - height) / 2;

            canvas.AddImageFittedIntoRectangle(_emblem, new Rectangle(x, y, width, height), false);
            canvas.RestoreState();
        }
    }
}

/// <summary>One test's past readings for one patient, laid out for print.</summary>
public record HistorySheet(
    string TestName, string TestCode, string CategoryName, string Department,
    IReadOnlyList<HistoryColumn> Columns,
    IReadOnlyList<HistoryParameterRow> Parameters,
    IReadOnlyList<HistoryNarrative> Narratives);

/// <summary>One reading being compared, newest first.</summary>
public record HistoryColumn(DateTime Date, string OrderCode);

/// <summary>
/// One parameter and what each compared reading said of it. Cells run in step
/// with <see cref="HistorySheet.Columns"/>, position for position, which is
/// what lets the grid be drawn a row at a time.
/// </summary>
public record HistoryParameterRow(
    string Name, string Unit, string ReferenceRange, IReadOnlyList<HistoryCell> Cells);

/// <summary>
/// One parameter's reading on one date. <c>RangeStatus</c> is the reading's
/// standing against its own reference range — "High", "Low" or blank — worked
/// out once on the server so the printed mark and the one on screen can never
/// disagree.
/// </summary>
public record HistoryCell(string Value, string Flag, string RangeStatus, bool IsNumeric);

public record HistoryNarrative(
    DateTime Date, string OrderCode, bool IsAbnormal, string Findings, string ResultedBy);
