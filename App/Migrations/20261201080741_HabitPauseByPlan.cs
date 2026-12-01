using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class HabitPauseByPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "KeepHabitIds",
                table: "UserSubscriptions",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "Habits",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<bool>(
                name: "Paused",
                table: "Habits",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StreakResetOn",
                table: "Habits",
                type: "date",
                nullable: true);

            // Existing habits: their routine's creation time (precise, one routine per habit so far),
            // unless their first execution is on an earlier day (a routine backfilled later), else now.
            // A downgrade keeps the oldest habits by this time.
            migrationBuilder.Sql(@"
                UPDATE ""Habits"" h SET ""CreatedAt"" = COALESCE(
                    CASE WHEN x.first_exec < date_trunc('day', x.routine_at) THEN x.first_exec ELSE x.routine_at END,
                    x.first_exec, now())
                FROM (
                    SELECT h2.""Id"",
                        (SELECT r.""CreatedAt"" FROM ""Routines"" r WHERE r.""Id"" = h2.""RoutineId"") AS routine_at,
                        (SELECT MIN(he.""Date"")::timestamp AT TIME ZONE 'UTC'
                           FROM ""HabitExecutions"" he
                           JOIN ""HabitVersions"" hv ON hv.""Id"" = he.""HabitVersionId""
                          WHERE hv.""HabitId"" = h2.""Id"") AS first_exec
                    FROM ""Habits"" h2
                ) x
                WHERE x.""Id"" = h.""Id"";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KeepHabitIds",
                table: "UserSubscriptions");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Habits");

            migrationBuilder.DropColumn(
                name: "Paused",
                table: "Habits");

            migrationBuilder.DropColumn(
                name: "StreakResetOn",
                table: "Habits");
        }
    }
}
