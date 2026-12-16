using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// Gives a read study the rest of its report.
    ///
    /// A lab order could hold one block of free text, <c>NarrativeFindings</c>,
    /// and that was the whole of what an ultrasound or an ECG could say. A
    /// radiology report is not one block: it names the region examined, states
    /// the question the study was asked to answer, describes what was seen,
    /// concludes, and sometimes adds a caveat. Those are different claims, and
    /// a clinician reads them differently — findings describe, impressions
    /// decide — so the sheet has to lay them out apart, which it can only do
    /// if they are stored apart.
    ///
    /// Four columns on <c>LabOrders</c>: <c>BodyPartExamined</c>,
    /// <c>ClinicalData</c>, <c>Impressions</c> and <c>ReportRemarks</c>. Each
    /// defaults to the empty string, so every existing order — measured or
    /// read — is already correct with no backfill: a measured test genuinely
    /// has none of them, and an old study keeps everything it had in
    /// <c>NarrativeFindings</c>.
    ///
    /// <c>ReportRemarks</c> rather than <c>Remarks</c> because
    /// <c>LabResults.Remarks</c> already annotates a single parameter, and the
    /// two are not the same note.
    ///
    /// The scaffolded UpdateData calls for seeded CreatedAt and PasswordHash
    /// are left out, as in every migration here. Re-running them would rewrite
    /// live seed rows on deploy.
    /// </summary>
    public partial class AddImagingReportFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BodyPartExamined",
                table: "LabOrders",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ClinicalData",
                table: "LabOrders",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Impressions",
                table: "LabOrders",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ReportRemarks",
                table: "LabOrders",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BodyPartExamined",
                table: "LabOrders");

            migrationBuilder.DropColumn(
                name: "ClinicalData",
                table: "LabOrders");

            migrationBuilder.DropColumn(
                name: "Impressions",
                table: "LabOrders");

            migrationBuilder.DropColumn(
                name: "ReportRemarks",
                table: "LabOrders");
        }
    }
}
