using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace procreate_api.Migrations
{
    /// <summary>
    /// Two columns on a test's parameter sheet: the heading a reading is filed
    /// under, and the readings offered for it at entry. Both default to empty,
    /// which is what every parameter written before now means — one ungrouped
    /// list, typed by hand — so there is nothing to backfill.
    ///
    /// Scaffolding also produced a long tail of UpdateData calls against the
    /// seeded rows: fresh timestamps, and fresh BCrypt hashes for the three
    /// seeded accounts. Those are not part of this change and have been taken
    /// out. The hashes are the reason — HasData re-hashes the seeded passwords
    /// on every build, so shipping them would quietly reset the password of
    /// any clinic whose administrator had changed theirs, back to the one in
    /// the source. The timestamps are the same churn without the harm, and
    /// they go for the same reason: a migration should say what it changes.
    /// </summary>
    public partial class AddParameterCategoryAndOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DisplayCategory",
                table: "TestParameters",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ResultOptions",
                table: "TestParameters",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DisplayCategory",
                table: "TestParameters");

            migrationBuilder.DropColumn(
                name: "ResultOptions",
                table: "TestParameters");
        }
    }
}
