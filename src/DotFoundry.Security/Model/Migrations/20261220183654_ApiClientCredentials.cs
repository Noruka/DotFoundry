using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DotFoundry.Security.Model.Migrations
{
    /// <inheritdoc />
    public partial class ApiClientCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "api_client_credential",
                schema: "dotfoundry_security",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SecretHash = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ExpiryNoticeSentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_api_client_credential", x => x.Id);
                    table.ForeignKey(
                        name: "FK_api_client_credential_OpenIddictApplications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalSchema: "dotfoundry_security",
                        principalTable: "OpenIddictApplications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_api_client_credential_ApplicationId",
                schema: "dotfoundry_security",
                table: "api_client_credential",
                column: "ApplicationId");

            migrationBuilder.Sql(CopySecretsSql);
        }

        /// <summary>
        /// Each client's single secret becomes its first credential, with the same hash and no expiry, so no client stops
        /// working.
        /// </summary>
        public const string CopySecretsSql = """
            INSERT INTO dotfoundry_security.api_client_credential ("Id", "ApplicationId", "Name", "SecretHash", "CreatedAt")
            SELECT gen_random_uuid(), a."Id", 'Initial', a."ClientSecret", now()
            FROM dotfoundry_security."OpenIddictApplications" a
            WHERE a."ClientSecret" IS NOT NULL AND a."ClientId" <> 'dotfoundry-web'
              AND NOT EXISTS (SELECT 1 FROM dotfoundry_security.api_client_credential c WHERE c."ApplicationId" = a."Id");
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "api_client_credential",
                schema: "dotfoundry_security");
        }
    }
}
