using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class SignInSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sign_in_settings",
                schema: "dotfoundry_security",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    AllowPasswordReset = table.Column<bool>(type: "boolean", nullable: false),
                    ResetLinkMinutes = table.Column<int>(type: "integer", nullable: false),
                    WelcomeLinkHours = table.Column<int>(type: "integer", nullable: false),
                    AllowPasskeys = table.Column<bool>(type: "boolean", nullable: false),
                    RequireStaffTwoFactor = table.Column<bool>(type: "boolean", nullable: false),
                    RequireProviderMfa = table.Column<bool>(type: "boolean", nullable: false),
                    AcceptedAmr = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MaxCredentialDays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sign_in_settings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sign_in_settings",
                schema: "dotfoundry_security");
        }
    }
}
