using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.Kahla.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationLegalHoldAndBans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Reports_AspNetUsers_TargetId",
                table: "Reports");

            migrationBuilder.DropForeignKey(
                name: "FK_Reports_AspNetUsers_TriggerId",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Reports_TriggerId",
                table: "Reports");

            migrationBuilder.AlterColumn<string>(
                name: "TriggerId",
                table: "Reports",
                type: "TEXT",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<string>(
                name: "TargetId",
                table: "Reports",
                type: "TEXT",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64);

            migrationBuilder.AddColumn<bool>(
                name: "LegalHold",
                table: "Reports",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionNotes",
                table: "Reports",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetentionUntilUtc",
                table: "Reports",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "TargetAttachmentPathSnapshot",
                table: "Reports",
                type: "TEXT",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetMessageOffset",
                table: "Reports",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetOidcSubHashSnapshot",
                table: "Reports",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetUserIdSnapshot",
                table: "Reports",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TriggerUserIdSnapshot",
                table: "Reports",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BanReason",
                table: "AspNetUsers",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BannedUntilUtc",
                table: "AspNetUsers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsBanned",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "BannedOidcSubjects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SubjectHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ReasonCategory = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ReasonDetail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RelatedReportId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BannedOidcSubjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BannedOidcSubjects_Reports_RelatedReportId",
                        column: x => x.RelatedReportId,
                        principalTable: "Reports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "EvidenceHolds",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReportId = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalAttachmentPath = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    QuarantinedPath = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Sha256Hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LegalHold = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvidenceHolds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvidenceHolds_Reports_ReportId",
                        column: x => x.ReportId,
                        principalTable: "Reports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ThreadBans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ThreadId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    BannedByUserId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    BanTime = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ThreadBans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ThreadBans_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ThreadBans_ChatThreads_ThreadId",
                        column: x => x.ThreadId,
                        principalTable: "ChatThreads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Reports_RetentionUntilUtc",
                table: "Reports",
                column: "RetentionUntilUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Reports_TriggerId_TargetId_Status",
                table: "Reports",
                columns: new[] { "TriggerId", "TargetId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_BannedOidcSubjects_ExpiresAtUtc",
                table: "BannedOidcSubjects",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_BannedOidcSubjects_RelatedReportId",
                table: "BannedOidcSubjects",
                column: "RelatedReportId");

            migrationBuilder.CreateIndex(
                name: "IX_BannedOidcSubjects_SubjectHash",
                table: "BannedOidcSubjects",
                column: "SubjectHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHolds_ExpiresAtUtc",
                table: "EvidenceHolds",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_EvidenceHolds_ReportId",
                table: "EvidenceHolds",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_ThreadBans_ThreadId_UserId",
                table: "ThreadBans",
                columns: new[] { "ThreadId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ThreadBans_UserId",
                table: "ThreadBans",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Reports_AspNetUsers_TargetId",
                table: "Reports",
                column: "TargetId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Reports_AspNetUsers_TriggerId",
                table: "Reports",
                column: "TriggerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.Sql("""
                UPDATE Reports
                SET TriggerUserIdSnapshot = COALESCE(TriggerId, ''),
                    TargetUserIdSnapshot = COALESCE(TargetId, ''),
                    RetentionUntilUtc = datetime(ReportTime, '+180 days')
                WHERE TriggerUserIdSnapshot = ''
                   OR TargetUserIdSnapshot = ''
                   OR RetentionUntilUtc < '1970-01-01';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Reports_AspNetUsers_TargetId",
                table: "Reports");

            migrationBuilder.DropForeignKey(
                name: "FK_Reports_AspNetUsers_TriggerId",
                table: "Reports");

            migrationBuilder.DropTable(
                name: "BannedOidcSubjects");

            migrationBuilder.DropTable(
                name: "EvidenceHolds");

            migrationBuilder.DropTable(
                name: "ThreadBans");

            migrationBuilder.DropIndex(
                name: "IX_Reports_RetentionUntilUtc",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Reports_TriggerId_TargetId_Status",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "LegalHold",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "ResolutionNotes",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "RetentionUntilUtc",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "TargetAttachmentPathSnapshot",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "TargetMessageOffset",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "TargetOidcSubHashSnapshot",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "TargetUserIdSnapshot",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "TriggerUserIdSnapshot",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "BanReason",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "BannedUntilUtc",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "IsBanned",
                table: "AspNetUsers");

            migrationBuilder.AlterColumn<string>(
                name: "TriggerId",
                table: "Reports",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "TargetId",
                table: "Reports",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Reports_TriggerId",
                table: "Reports",
                column: "TriggerId");

            migrationBuilder.AddForeignKey(
                name: "FK_Reports_AspNetUsers_TargetId",
                table: "Reports",
                column: "TargetId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Reports_AspNetUsers_TriggerId",
                table: "Reports",
                column: "TriggerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
