using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class UserCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "UserCode",
                schema: "dotfoundry_security",
                table: "user",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_UserCode",
                schema: "dotfoundry_security",
                table: "user",
                column: "UserCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_UserCode",
                schema: "dotfoundry_security",
                table: "user");

            migrationBuilder.DropColumn(
                name: "UserCode",
                schema: "dotfoundry_security",
                table: "user");
        }
    }
}
