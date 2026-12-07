using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalApiProxy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BrowserPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AllowedMethods",
                table: "ProxyProfiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS");

            migrationBuilder.AddColumn<string>(
                name: "AllowedRequestHeaders",
                table: "ProxyProfiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "Authorization,Content-Type");

            migrationBuilder.AddColumn<string>(
                name: "ExposedResponseHeaders",
                table: "ProxyProfiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "Location,Retry-After,X-Request-Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowedMethods",
                table: "ProxyProfiles");

            migrationBuilder.DropColumn(
                name: "AllowedRequestHeaders",
                table: "ProxyProfiles");

            migrationBuilder.DropColumn(
                name: "ExposedResponseHeaders",
                table: "ProxyProfiles");
        }
    }
}
