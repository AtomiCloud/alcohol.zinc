using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class FreezeStarterWeeklyBridge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preflight (z91464t72r): a user with two protection rows would break the unique index.
            // Fail with a diagnostic instead of summing or deleting balances; resolving them needs an
            // approved plan. Negative balances would break the new check the same way.
            migrationBuilder.Sql(@"
DO $$
DECLARE dup text; neg int;
BEGIN
  SELECT string_agg(""UserId"" || ' (' || n || ' rows)', ', ') INTO dup
  FROM (SELECT ""UserId"", count(*) n FROM ""UserProtections"" GROUP BY ""UserId"" HAVING count(*) > 1) d;
  IF dup IS NOT NULL THEN
    RAISE EXCEPTION 'FreezeStarterWeeklyBridge preflight: duplicate UserProtections rows for %', dup;
  END IF;
  SELECT count(*) INTO neg FROM ""UserProtections"" WHERE ""FreezeCurrent"" < 0;
  IF neg > 0 THEN
    RAISE EXCEPTION 'FreezeStarterWeeklyBridge preflight: % UserProtections rows have a negative balance', neg;
  END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "IX_UserProtections_UserId",
                table: "UserProtections");

            migrationBuilder.AddColumn<DateOnly>(
                name: "EarningStartsOn",
                table: "UserProtections",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LastEvaluatedWeek",
                table: "UserProtections",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StarterAllowanceClaimed",
                table: "UserProtections",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "PolicyActivations",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PolicyActivations", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "UserFreezeWeekAwards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WeekStart = table.Column<DateOnly>(type: "date", nullable: false),
                    Timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EvaluatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Amount = table.Column<int>(type: "integer", nullable: false),
                    Outcome = table.Column<byte>(type: "smallint", nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserFreezeWeekAwards", x => x.Id);
                    table.CheckConstraint("CK_UserFreezeWeekAwards_Amount", "\"Amount\" IN (0, 1)");
                    table.ForeignKey(
                        name: "FK_UserFreezeWeekAwards_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserProtections_UserId",
                table: "UserProtections",
                column: "UserId",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserProtections_FreezeCurrent_NonNegative",
                table: "UserProtections",
                sql: "\"FreezeCurrent\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserProtections_StarterAllowanceClaimed",
                table: "UserProtections",
                sql: "\"StarterAllowanceClaimed\" IN (0, 3, 5)");

            migrationBuilder.CreateIndex(
                name: "IX_UserFreezeWeekAwards_UserId_WeekStart",
                table: "UserFreezeWeekAwards",
                columns: ["UserId", "WeekStart"],
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PolicyActivations");

            migrationBuilder.DropTable(
                name: "UserFreezeWeekAwards");

            migrationBuilder.DropIndex(
                name: "IX_UserProtections_UserId",
                table: "UserProtections");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UserProtections_FreezeCurrent_NonNegative",
                table: "UserProtections");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UserProtections_StarterAllowanceClaimed",
                table: "UserProtections");

            migrationBuilder.DropColumn(
                name: "EarningStartsOn",
                table: "UserProtections");

            migrationBuilder.DropColumn(
                name: "LastEvaluatedWeek",
                table: "UserProtections");

            migrationBuilder.DropColumn(
                name: "StarterAllowanceClaimed",
                table: "UserProtections");

            migrationBuilder.CreateIndex(
                name: "IX_UserProtections_UserId",
                table: "UserProtections",
                column: "UserId");
        }
    }
}
