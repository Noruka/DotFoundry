using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class RemoveExternalLicensing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExternalLicenses",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "ExternalOrganizations",
                schema: "dotfoundry_security",
                table: "user");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<string>>(
                name: "ExternalLicenses",
                schema: "dotfoundry_security",
                table: "user",
                type: "text[]",
                nullable: false);

            migrationBuilder.AddColumn<List<string>>(
                name: "ExternalOrganizations",
                schema: "dotfoundry_security",
                table: "user",
                type: "text[]",
                nullable: false);
        }
    }
}
