using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class UserCulture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Language",
                schema: "dotfoundry_security",
                table: "user",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Region",
                schema: "dotfoundry_security",
                table: "user",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Language",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "Region",
                schema: "dotfoundry_security",
                table: "user");
        }
    }
}
