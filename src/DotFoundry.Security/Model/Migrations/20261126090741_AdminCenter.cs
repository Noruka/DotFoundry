using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class AdminCenter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomerCode",
                schema: "dotfoundry_security",
                table: "role",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerCode",
                schema: "dotfoundry_security",
                table: "permission_set",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "owner_default_grant",
                schema: "dotfoundry_security",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    EnvironmentName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_owner_default_grant", x => new { x.UserId, x.EnvironmentName });
                    table.ForeignKey(
                        name: "FK_owner_default_grant_user_UserId",
                        column: x => x.UserId,
                        principalSchema: "dotfoundry_security",
                        principalTable: "user",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_role_assignment",
                schema: "dotfoundry_security",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EnvironmentName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_role_assignment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_user_role_assignment_role_RoleId",
                        column: x => x.RoleId,
                        principalSchema: "dotfoundry_security",
                        principalTable: "role",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_user_role_assignment_user_UserId",
                        column: x => x.UserId,
                        principalSchema: "dotfoundry_security",
                        principalTable: "user",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_user_role_assignment_CustomerCode",
                schema: "dotfoundry_security",
                table: "user_role_assignment",
                column: "CustomerCode");

            migrationBuilder.CreateIndex(
                name: "IX_user_role_assignment_RoleId",
                schema: "dotfoundry_security",
                table: "user_role_assignment",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_user_role_assignment_UserId_RoleId_CustomerCode_Environment~",
                schema: "dotfoundry_security",
                table: "user_role_assignment",
                columns: new[] { "UserId", "RoleId", "CustomerCode", "EnvironmentName" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "owner_default_grant",
                schema: "dotfoundry_security");

            migrationBuilder.DropTable(
                name: "user_role_assignment",
                schema: "dotfoundry_security");

            migrationBuilder.DropColumn(
                name: "CustomerCode",
                schema: "dotfoundry_security",
                table: "role");

            migrationBuilder.DropColumn(
                name: "CustomerCode",
                schema: "dotfoundry_security",
                table: "permission_set");
        }
    }
}
