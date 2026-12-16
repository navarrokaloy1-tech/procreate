using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// Lets a visit be charged for something that is not a test.
    ///
    /// A visit's total was the sum of its lab orders, so the consultation
    /// itself was free of charge as far as the system was concerned, and so
    /// was every procedure, vaccination or dressing the clinic bills for
    /// directly. The cashier had nothing to take payment against for any of
    /// them, and the release gate — which reads what a charge has been paid —
    /// had nothing to read.
    ///
    /// <c>VisitCharges</c> is that line. It carries the same two figures a
    /// lab order does, what it was charged at and what has been collected
    /// against it, so the counter and the gate can treat a consultation fee
    /// and a CBC the same way. The description and the price are copied onto
    /// the row rather than looked up, for the same reason an order snapshots
    /// its price: retiring or repricing a service must not rewrite what a
    /// patient was charged last month.
    ///
    /// <c>BillItems.LabOrderId</c> becomes nullable and gains a
    /// <c>VisitChargeId</c> beside it, so a receipt line can name either kind
    /// of charge. Both are Restrict: taking a charge off a visit must leave
    /// the receipt that paid for it standing, because the money was taken and
    /// the record of it has to survive.
    ///
    /// No backfill. Every existing visit keeps exactly the charges it had,
    /// and a visit with no service lines rolls up to the same total it does
    /// today.
    ///
    /// The scaffolded UpdateData calls for seeded CreatedAt and PasswordHash
    /// are left out, as in every migration here. Re-running them would rewrite
    /// live seed rows on deploy.
    /// </summary>
    public partial class AddVisitServiceCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "LabOrderId",
                table: "BillItems",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "VisitChargeId",
                table: "BillItems",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VisitCharges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VisitId = table.Column<int>(type: "integer", nullable: false),
                    ProductId = table.Column<int>(type: "integer", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: false),
                    ChargedAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    AmountPaid = table.Column<decimal>(type: "numeric", nullable: false),
                    CancelledAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CancelledBy = table.Column<string>(type: "text", nullable: false),
                    CancelReason = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitCharges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitCharges_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_VisitCharges_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillItems_VisitChargeId",
                table: "BillItems",
                column: "VisitChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitCharges_ProductId",
                table: "VisitCharges",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitCharges_VisitId",
                table: "VisitCharges",
                column: "VisitId");

            migrationBuilder.AddForeignKey(
                name: "FK_BillItems_VisitCharges_VisitChargeId",
                table: "BillItems",
                column: "VisitChargeId",
                principalTable: "VisitCharges",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BillItems_VisitCharges_VisitChargeId",
                table: "BillItems");

            migrationBuilder.DropTable(
                name: "VisitCharges");

            migrationBuilder.DropIndex(
                name: "IX_BillItems_VisitChargeId",
                table: "BillItems");

            migrationBuilder.DropColumn(
                name: "VisitChargeId",
                table: "BillItems");

            // Only safe while no receipt line names a service, which is why
            // the table above goes first: a line that paid for a consultation
            // has no lab order to fall back on.
            migrationBuilder.AlterColumn<int>(
                name: "LabOrderId",
                table: "BillItems",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
