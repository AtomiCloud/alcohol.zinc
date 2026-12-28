using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class QuestGoalUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "GoalUnit",
                table: "Challenges",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(8)",
                oldMaxLength: 8,
                oldNullable: true);

            // Older quests said "min"; the unit list says "minutes".
            migrationBuilder.Sql("""UPDATE "Challenges" SET "GoalUnit" = 'minutes' WHERE "GoalUnit" = 'min';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "Challenges" SET "GoalUnit" = 'min' WHERE "GoalUnit" = 'minutes';""");
            migrationBuilder.Sql("""UPDATE "Challenges" SET "GoalUnit" = LEFT("GoalUnit", 8) WHERE LENGTH("GoalUnit") > 8;""");

            migrationBuilder.AlterColumn<string>(
                name: "GoalUnit",
                table: "Challenges",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24,
                oldNullable: true);
        }
    }
}
