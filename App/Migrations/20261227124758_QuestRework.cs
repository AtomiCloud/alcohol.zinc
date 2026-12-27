using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Migrations
{
    /// <inheritdoc />
    public partial class QuestRework : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Quests replace the circle challenges, which only ever held test data (the app never shipped
            // them): their habits are retired, their open checks and notifications go, then the rows.
            migrationBuilder.Sql(@"
                DELETE FROM ""HabitChecks"" WHERE ""Status"" = 0 AND ""HabitId"" IN
                  (SELECT ""Id"" FROM ""Habits"" WHERE ""ChallengeId"" IS NOT NULL);
                UPDATE ""Habits"" SET ""DeletedAt"" = now() WHERE ""ChallengeId"" IS NOT NULL AND ""DeletedAt"" IS NULL;
                DELETE FROM ""InboxNotifications"" WHERE ""Kind"" LIKE 'circle\_%' OR ""Kind"" LIKE 'challenge\_%';
                DELETE FROM ""ChallengeNudges"";
                DELETE FROM ""ChallengeDays"";
                DELETE FROM ""ChallengeParticipants"";
                DELETE FROM ""Challenges"";");

            migrationBuilder.DropForeignKey(
                name: "FK_Challenges_Circles_CircleId",
                table: "Challenges");

            migrationBuilder.DropTable(
                name: "CircleInvites");

            migrationBuilder.DropTable(
                name: "CircleLinks");

            migrationBuilder.DropTable(
                name: "CircleMembers");

            migrationBuilder.DropTable(
                name: "Circles");

            migrationBuilder.DropIndex(
                name: "IX_Challenges_CircleId",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "CircleId",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "EndedOn",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "JoinDeadlineUtc",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "InvitedAtUtc",
                table: "ChallengeParticipants");

            migrationBuilder.DropColumn(
                name: "SlotReleasedAtUtc",
                table: "ChallengeParticipants");

            migrationBuilder.RenameColumn(
                name: "Weeks",
                table: "Challenges",
                newName: "LengthDays");

            migrationBuilder.RenameColumn(
                name: "OpenToLink",
                table: "Challenges",
                newName: "AutoLetIn");

            migrationBuilder.RenameColumn(
                name: "GraceUsedOn",
                table: "ChallengeParticipants",
                newName: "StartsOn");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "StartDate",
                table: "Challenges",
                type: "date",
                nullable: true,
                oldClrType: typeof(DateOnly),
                oldType: "date");

            migrationBuilder.AddColumn<string>(
                name: "Activity",
                table: "Challenges",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AllowNfc",
                table: "Challenges",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AllowStrava",
                table: "Challenges",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Cover",
                table: "Challenges",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "GoalAmount",
                table: "Challenges",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GoalUnit",
                table: "Challenges",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Habit",
                table: "Challenges",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "Challenges",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "NextId",
                table: "Challenges",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousId",
                table: "Challenges",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Timezone",
                table: "ChallengeParticipants",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTime>(
                name: "JoinedAtUtc",
                table: "ChallengeParticipants",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvitedByUserId",
                table: "ChallengeParticipants",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LeftOn",
                table: "ChallengeParticipants",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OwnGoal",
                table: "ChallengeParticipants",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShareDone",
                table: "ChallengeParticipants",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GraceUsed",
                table: "ChallengeDays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ChallengeLinks",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ChallengeId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChallengeLinks", x => x.Code);
                    table.ForeignKey(
                        name: "FK_ChallengeLinks_Challenges_ChallengeId",
                        column: x => x.ChallengeId,
                        principalTable: "Challenges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChallengeLinks_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestPushes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Date = table.Column<DateOnly>(type: "date", nullable: true),
                    ActorUserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    Timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DedupeKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    NotBeforeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Buzzed = table.Column<bool>(type: "boolean", nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestPushes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestPushes_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChallengeLinks_ChallengeId_UserId",
                table: "ChallengeLinks",
                columns: ["ChallengeId", "UserId"]);

            migrationBuilder.CreateIndex(
                name: "IX_ChallengeLinks_UserId",
                table: "ChallengeLinks",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_QuestPushes_DedupeKey",
                table: "QuestPushes",
                column: "DedupeKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuestPushes_Status_NotBeforeUtc",
                table: "QuestPushes",
                columns: ["Status", "NotBeforeUtc"]);

            migrationBuilder.CreateIndex(
                name: "IX_QuestPushes_UserId_SentAtUtc",
                table: "QuestPushes",
                columns: ["UserId", "SentAtUtc"]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChallengeLinks");

            migrationBuilder.DropTable(
                name: "QuestPushes");

            migrationBuilder.DropColumn(
                name: "Activity",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "AllowNfc",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "AllowStrava",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "Cover",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "GoalAmount",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "GoalUnit",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "Habit",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "NextId",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "PreviousId",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "InvitedByUserId",
                table: "ChallengeParticipants");

            migrationBuilder.DropColumn(
                name: "LeftOn",
                table: "ChallengeParticipants");

            migrationBuilder.DropColumn(
                name: "OwnGoal",
                table: "ChallengeParticipants");

            migrationBuilder.DropColumn(
                name: "ShareDone",
                table: "ChallengeParticipants");

            migrationBuilder.DropColumn(
                name: "GraceUsed",
                table: "ChallengeDays");

            migrationBuilder.RenameColumn(
                name: "LengthDays",
                table: "Challenges",
                newName: "Weeks");

            migrationBuilder.RenameColumn(
                name: "AutoLetIn",
                table: "Challenges",
                newName: "OpenToLink");

            migrationBuilder.RenameColumn(
                name: "StartsOn",
                table: "ChallengeParticipants",
                newName: "GraceUsedOn");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "StartDate",
                table: "Challenges",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1),
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CircleId",
                table: "Challenges",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateOnly>(
                name: "EndedOn",
                table: "Challenges",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "JoinDeadlineUtc",
                table: "Challenges",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AlterColumn<string>(
                name: "Timezone",
                table: "ChallengeParticipants",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<DateTime>(
                name: "JoinedAtUtc",
                table: "ChallengeParticipants",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<DateTime>(
                name: "InvitedAtUtc",
                table: "ChallengeParticipants",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "SlotReleasedAtUtc",
                table: "ChallengeParticipants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Circles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ArchivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Circles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Circles_Users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CircleInvites",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CircleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InviteeUserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    InviterUserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResolvedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CircleInvites", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CircleInvites_Circles_CircleId",
                        column: x => x.CircleId,
                        principalTable: "Circles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CircleInvites_Users_InviteeUserId",
                        column: x => x.InviteeUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CircleInvites_Users_InviterUserId",
                        column: x => x.InviterUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CircleLinks",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CircleId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChallengeId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CircleLinks", x => x.Code);
                    table.ForeignKey(
                        name: "FK_CircleLinks_Circles_CircleId",
                        column: x => x.CircleId,
                        principalTable: "Circles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CircleMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CircleId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    JoinedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CircleMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CircleMembers_Circles_CircleId",
                        column: x => x.CircleId,
                        principalTable: "Circles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CircleMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Challenges_CircleId",
                table: "Challenges",
                column: "CircleId");

            migrationBuilder.CreateIndex(
                name: "IX_CircleInvites_CircleId_InviteeUserId",
                table: "CircleInvites",
                columns: ["CircleId", "InviteeUserId"],
                unique: true,
                filter: "\"Status\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CircleInvites_InviteeUserId",
                table: "CircleInvites",
                column: "InviteeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CircleInvites_InviterUserId",
                table: "CircleInvites",
                column: "InviterUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CircleLinks_CircleId",
                table: "CircleLinks",
                column: "CircleId");

            migrationBuilder.CreateIndex(
                name: "IX_CircleMembers_CircleId_UserId",
                table: "CircleMembers",
                columns: ["CircleId", "UserId"],
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CircleMembers_UserId",
                table: "CircleMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Circles_OwnerUserId",
                table: "Circles",
                column: "OwnerUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Challenges_Circles_CircleId",
                table: "Challenges",
                column: "CircleId",
                principalTable: "Circles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
