using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using System;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// What a test was charged at when it was ordered, who took a payment, and
    /// the table behind the half-built forgotten-password flow.
    ///
    /// LabOrders.ChargedAmount is the one that matters. A visit's total used to
    /// be added up from LabTest.Price at four different moments, so the figure
    /// drifted whenever the catalogue changed and a cancelled test went on
    /// being charged for. Carrying the charge on the order fixes the figure at
    /// the moment the work was ordered, which is the only moment it can honestly
    /// be fixed at.
    ///
    /// Existing orders are backfilled from today's catalogue price. That is an
    /// estimate, not a record — the real charge was never kept — but leaving
    /// them at zero would read as free work and let every historical visit
    /// release unpaid, which is the exact thing this is meant to stop. Only
    /// rows still at zero are written, so re-running it cannot overwrite a
    /// charge that was genuinely recorded. An order whose test has since been
    /// deleted from the catalogue stays at zero; there is nothing left to
    /// price it from.
    ///
    /// Nothing here deletes or rewrites clinical data. The two columns on Bills
    /// are blank and null by default, so every bill already on file reads as
    /// taken by nobody, which is the truth about them.
    ///
    /// PasswordResetTokens comes along because its model was committed in
    /// 64124d3 without a migration, leaving the snapshot out of step; every
    /// later migration would have carried it otherwise. The table is created
    /// empty and nothing reads it yet.
    ///
    /// Scaffolding also produced UpdateData for every seeded CreatedAt and
    /// PasswordHash, because the seed builds those at model-build time. They
    /// are noise, and re-running them would rewrite live seed rows on deploy,
    /// so they are left out here as in the migrations before this one.
    /// </summary>
    public partial class AddChargeSnapshotAndCashier : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ChargedAmount",
                table: "LabOrders",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "TakenBy",
                table: "Bills",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "TakenByUserId",
                table: "Bills",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PasswordResetTokens",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    TokenHash = table.Column<string>(type: "text", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RetiredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RequestedFromIp = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PasswordResetTokens_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetTokens_UserId",
                table: "PasswordResetTokens",
                column: "UserId");

            // See the note above: an estimate for rows that never recorded one,
            // and only for those.
            migrationBuilder.Sql("""
                UPDATE "LabOrders"
                   SET "ChargedAmount" = COALESCE(
                       (SELECT "Price" FROM "LabTests" WHERE "LabTests"."Id" = "LabOrders"."LabTestId"),
                       0)
                 WHERE "ChargedAmount" = 0
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PasswordResetTokens");

            migrationBuilder.DropColumn(
                name: "ChargedAmount",
                table: "LabOrders");

            migrationBuilder.DropColumn(
                name: "TakenBy",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "TakenByUserId",
                table: "Bills");
        }
    }
}
