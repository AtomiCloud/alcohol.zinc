using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class StravaActivityDistance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "DistanceM",
                table: "StravaActivities",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MovingTimeS",
                table: "StravaActivities",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DistanceM",
                table: "StravaActivities");

            migrationBuilder.DropColumn(
                name: "MovingTimeS",
                table: "StravaActivities");
        }
    }
}
