using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// Joins the money to the work.
    ///
    /// A bill recorded a lump sum against a visit, so the only question the
    /// system could answer was whether a visit had been settled. "Has this CBC
    /// been paid for?" had no answer anywhere, which meant a part-paid visit
    /// either held every result back or released them all.
    ///
    /// Three things change that: <c>BillItems</c> records which tests a payment
    /// bought, <c>LabOrders.AmountPaid</c> carries each test's share of what has
    /// been collected, and <c>Visits.UnallocatedCredit</c> holds money no live
    /// test is carrying — paid in advance, or freed when a test that had been
    /// paid for was cancelled.
    ///
    /// The backfill at the end splits what each existing visit has already
    /// collected across its live tests, oldest first, which is the same rule
    /// the allocator applies from here on. It is a reconstruction, not a
    /// record: nothing was ever written down about which test an old payment
    /// was for, so for a part-paid visit the split is this rule's best guess.
    /// Settled and unpaid visits are exact either way.
    ///
    /// The scaffolded UpdateData calls for seeded CreatedAt and PasswordHash
    /// are left out, as in every migration here. Re-running them would rewrite
    /// live seed rows on deploy.
    /// </summary>
    public partial class AddPerTestPaymentAllocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "UnallocatedCredit",
                table: "Visits",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "AmountPaid",
                table: "LabOrders",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "BillItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    BillId = table.Column<int>(type: "integer", nullable: false),
                    LabOrderId = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    AmountPaid = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillItems_Bills_BillId",
                        column: x => x.BillId,
                        principalTable: "Bills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);

                    // Restrict, not Cascade: cancelling a test must leave the
                    // receipt that paid for it standing. The money was taken
                    // and the record of it has to outlive the work.
                    table.ForeignKey(
                        name: "FK_BillItems_LabOrders_LabOrderId",
                        column: x => x.LabOrderId,
                        principalTable: "LabOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillItems_BillId",
                table: "BillItems",
                column: "BillId");

            migrationBuilder.CreateIndex(
                name: "IX_BillItems_LabOrderId",
                table: "BillItems",
                column: "LabOrderId");

            // Spread each visit's collected money over its live tests, oldest
            // first, stopping when the money runs out. A running total over
            // the preceding orders gives the same answer as the allocator's
            // loop: a test is paid for to the extent the money reaches it.
            migrationBuilder.Sql("""
                WITH ordered AS (
                    SELECT o."Id",
                           o."VisitId",
                           o."ChargedAmount",
                           COALESCE(SUM(o."ChargedAmount") OVER (
                               PARTITION BY o."VisitId"
                               ORDER BY o."Id"
                               ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING
                           ), 0) AS "ChargedBefore"
                      FROM "LabOrders" o
                     WHERE o."CancelledAt" IS NULL
                       AND o."Status" <> 'Cancelled'
                )
                UPDATE "LabOrders" lo
                   SET "AmountPaid" = GREATEST(
                           LEAST(v."AmountPaid" - ordered."ChargedBefore", ordered."ChargedAmount"),
                           0)
                  FROM ordered
                  JOIN "Visits" v ON v."Id" = ordered."VisitId"
                 WHERE lo."Id" = ordered."Id"
                """);

            // Whatever the tests did not take is credit the visit is holding.
            migrationBuilder.Sql("""
                UPDATE "Visits" v
                   SET "UnallocatedCredit" = GREATEST(
                       v."AmountPaid" - COALESCE((
                           SELECT SUM(o."AmountPaid")
                             FROM "LabOrders" o
                            WHERE o."VisitId" = v."Id"
                       ), 0), 0)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillItems");

            migrationBuilder.DropColumn(
                name: "UnallocatedCredit",
                table: "Visits");

            migrationBuilder.DropColumn(
                name: "AmountPaid",
                table: "LabOrders");
        }
    }
}
