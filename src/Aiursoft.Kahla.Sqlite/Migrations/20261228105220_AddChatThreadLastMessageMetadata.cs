using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.Kahla.Sqlite.Migrations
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
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastMessageSenderId",
                table: "ChatThreads",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastMessageTime",
                table: "ChatThreads",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TotalMessageCount",
                table: "ChatThreads",
                type: "INTEGER",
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
