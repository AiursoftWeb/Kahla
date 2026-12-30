using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.Kahla.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddUserLegalTermsAcceptance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AcceptedLegalTermsAtUtc",
                table: "AspNetUsers",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcceptedLegalTermsVersion",
                table: "AspNetUsers",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcceptedLegalTermsAtUtc",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "AcceptedLegalTermsVersion",
                table: "AspNetUsers");
        }
    }
}
