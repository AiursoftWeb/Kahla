using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.Kahla.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddChatThreadLastMessageMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastMessagePreview",
                table: "ChatThreads",
                type: "varchar(128)",
                maxLength: 128,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "LastMessageSenderId",
                table: "ChatThreads",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastMessageTime",
                table: "ChatThreads",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TotalMessageCount",
                table: "ChatThreads",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastMessagePreview",
                table: "ChatThreads");

            migrationBuilder.DropColumn(
                name: "LastMessageSenderId",
                table: "ChatThreads");

            migrationBuilder.DropColumn(
                name: "LastMessageTime",
                table: "ChatThreads");

            migrationBuilder.DropColumn(
                name: "TotalMessageCount",
                table: "ChatThreads");
        }
    }
}
