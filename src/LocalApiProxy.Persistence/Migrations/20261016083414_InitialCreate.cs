using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalApiProxy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    CertificateThumbprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSettings", x => x.Id);
                    table.CheckConstraint("CK_Settings_Singleton", "Id = 1");
                });

            migrationBuilder.CreateTable(
                name: "ProxyProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    UpstreamBaseUrl = table.Column<string>(type: "TEXT", nullable: false),
                    Protocol = table.Column<string>(type: "TEXT", nullable: false),
                    PortMode = table.Column<string>(type: "TEXT", nullable: false),
                    PreferredPort = table.Column<int>(type: "INTEGER", nullable: true),
                    LastPort = table.Column<int>(type: "INTEGER", nullable: true),
                    AutoStart = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConnectTimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    ActivityTimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxRequestBodyBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    RewriteRedirects = table.Column<bool>(type: "INTEGER", nullable: false),
                    ForwardedHeaders = table.Column<bool>(type: "INTEGER", nullable: false),
                    LocalCorsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AllowCredentials = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProxyProfiles", x => x.Id);
                    table.CheckConstraint("CK_Profile_Enums", "Protocol IN ('Https', 'Http') AND PortMode IN ('Automatic', 'Fixed')");
                    table.CheckConstraint("CK_Profile_Limits", "ConnectTimeoutSeconds BETWEEN 1 AND 3600 AND ActivityTimeoutSeconds BETWEEN 1 AND 86400 AND MaxRequestBodyBytes > 0");
                    table.CheckConstraint("CK_Profile_Name", "length(trim(Name)) BETWEEN 1 AND 200");
                    table.CheckConstraint("CK_Profile_Ports", "(PreferredPort IS NULL OR PreferredPort BETWEEN 1 AND 65535) AND (LastPort IS NULL OR LastPort BETWEEN 1 AND 65535) AND (PortMode <> 'Fixed' OR PreferredPort IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "ProfileAllowedOrigins",
                columns: table => new
                {
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Origin = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfileAllowedOrigins", x => new { x.ProfileId, x.Origin });
                    table.ForeignKey(
                        name: "FK_ProfileAllowedOrigins_ProxyProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "ProxyProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppSettings");

            migrationBuilder.DropTable(
                name: "ProfileAllowedOrigins");

            migrationBuilder.DropTable(
                name: "ProxyProfiles");
        }
    }
}
