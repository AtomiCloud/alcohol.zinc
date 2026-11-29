using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <summary>
    /// Activates freeze policy starter-weekly-v1 (ClickUp z91464t72r): every bridge-capable pod
    /// reads this marker in each locked transaction, so all of them switch together. Existing
    /// balances are reconciled lazily (first read, spend, purchase or hourly worker pass), never here.
    /// Ship only after the bridge release (FreezeStarterWeeklyBridge) runs on every pod.
    /// </summary>
    public partial class FreezeStarterWeeklyActivate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "INSERT INTO \"PolicyActivations\" (\"Key\", \"ActivatedAtUtc\") " +
                "VALUES ('starter-weekly-v1', now()) ON CONFLICT (\"Key\") DO NOTHING;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Grants and week rows already written stay; removing the marker only restores the legacy rule.
            migrationBuilder.Sql("DELETE FROM \"PolicyActivations\" WHERE \"Key\" = 'starter-weekly-v1';");
        }
    }
}
