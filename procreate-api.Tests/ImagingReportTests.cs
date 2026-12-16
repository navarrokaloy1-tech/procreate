using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using ProCreateApi.Controllers;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Pdf;

namespace ProCreateApi.Tests;

/// <summary>
/// The printed sheet for a read study. A radiology report is not one block of
/// prose: the region examined, the question asked, the findings, the
/// conclusion and any caveat are separate claims, and a clinician reads them
/// differently. These assert the sheet keeps them apart — and that a measured
/// test is untouched by any of it, since the same builder prints both.
/// </summary>
public class ImagingReportTests
{
    // ------------------------------------------------------------------
    // Harness
    // ------------------------------------------------------------------

    /// <summary>
    /// Enough of a hosting environment for the sheet builder, which only ever
    /// asks it where the Assets folder is. Pointed at a directory that does
    /// not exist on purpose: the emblem watermark is optional, and a sheet
    /// must still print without it.
    /// </summary>
    private sealed class StubEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "procreate-api.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.Combine(Path.GetTempPath(), "procreate-tests");
        public string EnvironmentName { get; set; } = "Testing";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
    }

    private static ResultSheetPdf Builder() => new(new StubEnvironment());

    private static ClinicSettings Clinic() => new()
    {
        Name = "Pro-Create Diagnostics",
        Tagline = "Fertility and Diagnostic Centre",
        SubTagline = "Caring for every beginning",
        DohLicenseNumber = "DOH-0001",
        MobileNumber = "0917 000 0000",
        Email = "clinic@example.test",
        Website = "https://example.test"
    };

    private static ResultDeliveryController.DeliveryPatientDto Patient() =>
        new(7, "PT-0007", "Maria Santos", "Female",
            new DateTime(1992, 4, 3), 34, "maria@example.test", "0917 111 1111");

    private static ResultDeliveryController.DeliveryDoctorDto Doctor() =>
        new(3, "Dr. Rochelle Cubelo", "Radiology", "0012345", false);

    /// <summary>A read study: no parameters, and a report around the findings.</summary>
    private static ResultDeliveryController.DeliveryResultDto Study(
        string findings = "Liver: normal in size.\nSpleen: not enlarged.",
        string bodyPart = "Whole Abdomen",
        string clinicalData = "Right upper quadrant pain",
        string impressions = "Unremarkable abdominal ultrasound.",
        string remarks = "Suggest correlation with laboratory findings.",
        IReadOnlyList<ResultDeliveryController.DeliveryImageDto>? images = null) =>
        new(11, "Ultrasound", "Imaging", "Ultrasound", "", "N/A", "Sonography",
            new DateTime(2026, 12, 14, 9, 0, 0), new DateTime(2026, 12, 14, 11, 0, 0),
            "SPX-0011", "Dr. Rochelle Cubelo", false,
            findings, "Dr. Rochelle Cubelo", "narrative",
            new List<ResultDeliveryController.DeliveryParameterDto>(),
            bodyPart, clinicalData, impressions, remarks, images);

    /// <summary>A measured test: parameters, and none of the report fields.</summary>
    private static ResultDeliveryController.DeliveryResultDto Measured() =>
        new(12, "Creatinine", "Laboratory", "Chemistry", "Chemistry Panel", "Serum", "Enzymatic",
            new DateTime(2026, 12, 14, 9, 0, 0), new DateTime(2026, 12, 14, 11, 0, 0),
            "SPX-0012", "Dr. Rochelle Cubelo", false,
            "", "Med Tech", "parameters",
            new List<ResultDeliveryController.DeliveryParameterDto>
            {
                new("Creatinine", "mg/dL", "0.6 - 1.2", "0.9", "Normal")
            });

    private static string TextOf(byte[] pdf)
    {
        using var ms = new MemoryStream(pdf);
        using var document = new PdfDocument(new PdfReader(ms));

        var text = new System.Text.StringBuilder();
        for (var page = 1; page <= document.GetNumberOfPages(); page++)
            text.AppendLine(PdfTextExtractor.GetTextFromPage(document.GetPage(page)));

        return text.ToString();
    }

    private static string SheetFor(params ResultDeliveryController.DeliveryResultDto[] results) =>
        TextOf(Builder().Build(
            Clinic(), Patient(), Doctor(), results,
            "Med Tech", includeSignature: true, qrPng: null, signatureImage: null));

    // ------------------------------------------------------------------
    // The report blocks
    // ------------------------------------------------------------------

    [Fact]
    public void A_read_study_prints_the_region_it_examined()
    {
        Assert.Contains("BODY PART EXAMINED: WHOLE ABDOMEN", SheetFor(Study()));
    }

    [Fact]
    public void A_read_study_prints_findings_impressions_and_remarks_as_separate_blocks()
    {
        var sheet = SheetFor(Study());

        Assert.Contains("FINDINGS", sheet);
        Assert.Contains("IMPRESSIONS", sheet);
        Assert.Contains("REMARKS", sheet);

        // Describing comes before concluding. A sheet that printed the
        // impression first would read as a diagnosis with notes attached.
        Assert.True(sheet.IndexOf("FINDINGS", StringComparison.Ordinal)
            < sheet.IndexOf("IMPRESSIONS", StringComparison.Ordinal));
    }

    [Fact]
    public void The_question_the_study_answers_prints_with_the_findings()
    {
        var sheet = SheetFor(Study(clinicalData: "Right upper quadrant pain"));

        Assert.Contains("Clinical data:", sheet);
        Assert.Contains("Right upper quadrant pain", sheet);
    }

    [Fact]
    public void Organ_lines_survive_as_written()
    {
        var sheet = SheetFor(Study(findings: "Liver: normal in size.\nSpleen: not enlarged."));

        Assert.Contains("Liver:", sheet);
        Assert.Contains("normal in size.", sheet);
        Assert.Contains("Spleen:", sheet);
        Assert.Contains("not enlarged.", sheet);
    }

    [Fact]
    public void An_empty_block_prints_no_heading()
    {
        // A heart-station strip with findings and nothing else must not come
        // out as a page of empty headings.
        var sheet = SheetFor(Study(bodyPart: "", clinicalData: "", impressions: "", remarks: ""));

        Assert.Contains("FINDINGS", sheet);
        Assert.DoesNotContain("IMPRESSIONS", sheet);
        Assert.DoesNotContain("REMARKS", sheet);
        Assert.DoesNotContain("BODY PART EXAMINED", sheet);
    }

    // ------------------------------------------------------------------
    // The disclaimer
    // ------------------------------------------------------------------

    [Fact]
    public void A_read_study_carries_the_reading_disclaimer()
    {
        Assert.Contains("subjective medical opinion", SheetFor(Study()));
    }

    [Fact]
    public void A_measured_test_carries_no_reading_disclaimer()
    {
        // A creatinine is a number against a reference range, not an opinion.
        Assert.DoesNotContain("subjective medical opinion", SheetFor(Measured()));
    }

    [Fact]
    public void A_sheet_holding_both_carries_the_disclaimer_once()
    {
        var sheet = SheetFor(Measured(), Study());

        Assert.Contains("Creatinine", sheet);
        Assert.Contains("IMPRESSIONS", sheet);

        var occurrences = sheet.Split("subjective medical opinion").Length - 1;
        Assert.Equal(1, occurrences);
    }

    // ------------------------------------------------------------------
    // A measured test is unchanged by any of this
    // ------------------------------------------------------------------

    [Fact]
    public void A_measured_test_still_prints_as_a_table()
    {
        var sheet = SheetFor(Measured());

        Assert.Contains("TEST", sheet);
        Assert.Contains("REF. RANGE", sheet);
        Assert.Contains("0.6 - 1.2", sheet);
        Assert.Contains("0.9", sheet);
    }

    [Fact]
    public void A_read_study_is_not_squeezed_into_the_measured_table()
    {
        // The table header is what gave an ultrasound a REF. RANGE column it
        // could never fill. A sheet of studies alone has no table at all.
        Assert.DoesNotContain("REF. RANGE", SheetFor(Study()));
    }

    // ------------------------------------------------------------------
    // Who signed it
    // ------------------------------------------------------------------

    [Fact]
    public void A_study_is_signed_by_a_reading_physician()
    {
        var sheet = SheetFor(Study());

        Assert.Contains("Reading Physician", sheet);
        Assert.DoesNotContain("Medical Technologist", sheet);
    }

    [Fact]
    public void A_measured_test_is_signed_by_a_medical_technologist()
    {
        Assert.Contains("Medical Technologist", SheetFor(Measured()));
    }

    [Fact]
    public void A_sheet_carrying_both_keeps_the_technologists_title()
    {
        // The left-hand signature on a mixed sheet covers the bench work.
        Assert.Contains("Medical Technologist", SheetFor(Measured(), Study()));
    }

    // ------------------------------------------------------------------
    // Scans
    // ------------------------------------------------------------------

    [Fact]
    public void A_scan_that_cannot_be_read_does_not_cost_the_patient_a_report()
    {
        var corrupt = new ResultDeliveryController.DeliveryImageDto(
            "Transverse view", "image/jpeg", new byte[] { 1, 2, 3, 4, 5 });

        var sheet = SheetFor(Study(images: new[] { corrupt }));

        // The sheet still prints, whole, with the unreadable scan left out.
        Assert.Contains("IMPRESSIONS", sheet);
        Assert.Contains("- End of Report -", sheet);
        Assert.DoesNotContain("Transverse view", sheet);
    }

    [Fact]
    public void A_scan_prints_with_its_caption()
    {
        var scan = new ResultDeliveryController.DeliveryImageDto(
            "Transverse view of the liver", "image/png", OnePixelPng());

        Assert.Contains("Transverse view of the liver", SheetFor(Study(images: new[] { scan })));
    }

    /// <summary>The smallest real PNG, so the test exercises the image path
    /// without carrying a scan around in the repository.</summary>
    private static byte[] OnePixelPng() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
}
