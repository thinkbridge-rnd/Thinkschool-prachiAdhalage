using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Quotes.Tests.Integration.SqlServerMigrations
{
    /// <inheritdoc />
    public partial class AddQuoteAuthorIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Author",
                table: "Quotes",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_Quotes_IsDeleted_Author",
                table: "Quotes",
                columns: new[] { "IsDeleted", "Author" })
                .Annotation("SqlServer:Include", new[] { "Text" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Quotes_IsDeleted_Author",
                table: "Quotes");

            migrationBuilder.AlterColumn<string>(
                name: "Author",
                table: "Quotes",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);
        }
    }
}
