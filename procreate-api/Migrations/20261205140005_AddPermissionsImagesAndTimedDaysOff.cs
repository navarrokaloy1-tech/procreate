using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// Who wrote a consultation note and whether it has since been edited;
    /// out-of-office windows inside a day; images filed against a diagnostic
    /// order; and the trail of who changed which clinical record.
    ///
    /// Nothing here deletes or rewrites existing clinical data. The columns
    /// added to SoapNotes are nullable or blank by default, so every note on
    /// file keeps its original author and reads as never edited until somebody
    /// actually edits it. DoctorDaysOff gains IsAllDay defaulting to true,
    /// which is what every row written before this meant.
    ///
    /// The one destructive-looking step is dropping the unique index on
    /// (DoctorId, Date) and putting a plain one back. The rows are untouched:
    /// the uniqueness simply has to go, because a doctor can now be out for
    /// part of a morning and part of an afternoon on the same date.
    ///
    /// Scaffolding also produced UpdateData for every seeded CreatedAt and
    /// PasswordHash, because the seed builds those at model-build time. They
    /// are noise, and re-running them would rewrite live seed rows on deploy,
    /// so they are left out here as in the migrations before this one.
    /// </summary>
    public partial class AddPermissionsImagesAndTimedDaysOff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DoctorDaysOff_DoctorId_Date",
                table: "DoctorDaysOff");

            migrationBuilder.AddColumn<int>(
                name: "CreatedByUserId",
                table: "SoapNotes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastEditedAt",
                table: "SoapNotes",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastEditedBy",
                table: "SoapNotes",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "LastEditedByUserId",
                table: "SoapNotes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EndTime",
                table: "DoctorDaysOff",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StartTime",
                table: "DoctorDaysOff",
                type: "text",
                nullable: false,
                defaultValue: "");

            // True, not false: a row written before part-days existed blocked
            // the whole date, and has to keep doing so.
            migrationBuilder.AddColumn<bool>(
                name: "IsAllDay",
                table: "DoctorDaysOff",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EntityType = table.Column<string>(type: "text", nullable: false),
                    EntityId = table.Column<int>(type: "integer", nullable: false),
                    PatientId = table.Column<int>(type: "integer", nullable: true),
                    Action = table.Column<string>(type: "text", nullable: false),
                    PerformedByUserId = table.Column<int>(type: "integer", nullable: true),
                    PerformedBy = table.Column<string>(type: "text", nullable: false),
                    PerformedByRole = table.Column<string>(type: "text", nullable: false),
                    Details = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LabOrderImages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LabOrderId = table.Column<int>(type: "integer", nullable: false),
                    PatientId = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Caption = table.Column<string>(type: "text", nullable: false),
                    UploadedBy = table.Column<string>(type: "text", nullable: false),
                    UploadedByUserId = table.Column<int>(type: "integer", nullable: true),
                    UploadedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LabOrderImages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LabOrderImages_LabOrders_LabOrderId",
                        column: x => x.LabOrderId,
                        principalTable: "LabOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DoctorDaysOff_DoctorId_Date",
                table: "DoctorDaysOff",
                columns: new[] { "DoctorId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CreatedAt",
                table: "AuditLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_EntityType_EntityId",
                table: "AuditLogs",
                columns: new[] { "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_LabOrderImages_LabOrderId",
                table: "LabOrderImages",
                column: "LabOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_LabOrderImages_PatientId",
                table: "LabOrderImages",
                column: "PatientId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditLogs");

            migrationBuilder.DropTable(
                name: "LabOrderImages");

            migrationBuilder.DropIndex(
                name: "IX_DoctorDaysOff_DoctorId_Date",
                table: "DoctorDaysOff");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "SoapNotes");

            migrationBuilder.DropColumn(
                name: "LastEditedAt",
                table: "SoapNotes");

            migrationBuilder.DropColumn(
                name: "LastEditedBy",
                table: "SoapNotes");

            migrationBuilder.DropColumn(
                name: "LastEditedByUserId",
                table: "SoapNotes");

            migrationBuilder.DropColumn(
                name: "EndTime",
                table: "DoctorDaysOff");

            migrationBuilder.DropColumn(
                name: "IsAllDay",
                table: "DoctorDaysOff");

            migrationBuilder.DropColumn(
                name: "StartTime",
                table: "DoctorDaysOff");

            // Going back means one block per doctor per date again, so any
            // extra part-day rows have to be cleared before the unique index
            // can be rebuilt. They are the rows this migration made possible.
            migrationBuilder.Sql("""
                DELETE FROM "DoctorDaysOff" a
                USING "DoctorDaysOff" b
                WHERE a."DoctorId" = b."DoctorId"
                  AND a."Date" = b."Date"
                  AND a."Id" > b."Id";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_DoctorDaysOff_DoctorId_Date",
                table: "DoctorDaysOff",
                columns: new[] { "DoctorId", "Date" },
                unique: true);
        }
    }
}
