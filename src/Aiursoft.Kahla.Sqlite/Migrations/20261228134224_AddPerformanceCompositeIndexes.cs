using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.Kahla.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_UserThreadRelations_ThreadId_JoinTime",
                table: "UserThreadRelations",
                columns: new[] { "ThreadId", "JoinTime" });

            migrationBuilder.DropIndex(
                name: "IX_UserThreadRelations_ThreadId",
                table: "UserThreadRelations");

            migrationBuilder.CreateIndex(
                name: "IX_ChatThreads_IsDirectMessage_AllowSearchByName",
                table: "ChatThreads",
                columns: new[] { "IsDirectMessage", "AllowSearchByName" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_UserThreadRelations_ThreadId",
                table: "UserThreadRelations",
                column: "ThreadId");

            migrationBuilder.DropIndex(
                name: "IX_UserThreadRelations_ThreadId_JoinTime",
                table: "UserThreadRelations");

            migrationBuilder.DropIndex(
                name: "IX_ChatThreads_IsDirectMessage_AllowSearchByName",
                table: "ChatThreads");
        }
    }
}
