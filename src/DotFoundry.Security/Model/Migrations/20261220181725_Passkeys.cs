using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class Passkeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user_passkey",
                schema: "dotfoundry_security",
                columns: table => new
                {
                    CredentialId = table.Column<byte[]>(type: "bytea", maxLength: 1024, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_passkey", x => x.CredentialId);
                    table.ForeignKey(
                        name: "FK_user_passkey_user_UserId",
                        column: x => x.UserId,
                        principalSchema: "dotfoundry_security",
                        principalTable: "user",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_user_passkey_UserId",
                schema: "dotfoundry_security",
                table: "user_passkey",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "user_passkey",
                schema: "dotfoundry_security");
        }
    }
}
