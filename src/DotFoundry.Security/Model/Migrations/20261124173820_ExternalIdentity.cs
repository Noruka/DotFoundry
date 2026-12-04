using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class ExternalIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<string>>(
                name: "ExternalLicenses",
                schema: "dotfoundry_security",
                table: "user",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<List<string>>(
                name: "ExternalOrganizations",
                schema: "dotfoundry_security",
                table: "user",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<string>(
                name: "ExternalSubject",
                schema: "dotfoundry_security",
                table: "user",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_ExternalSubject",
                schema: "dotfoundry_security",
                table: "user",
                column: "ExternalSubject",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_ExternalSubject",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "ExternalLicenses",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "ExternalOrganizations",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "ExternalSubject",
                schema: "dotfoundry_security",
                table: "user");
        }
    }
}
