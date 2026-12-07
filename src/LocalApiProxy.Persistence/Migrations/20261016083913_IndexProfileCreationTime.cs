using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalApiProxy.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexProfileCreationTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ProxyProfiles_CreatedUtc",
                table: "ProxyProfiles",
                column: "CreatedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProxyProfiles_CreatedUtc",
                table: "ProxyProfiles");
        }
    }
}
