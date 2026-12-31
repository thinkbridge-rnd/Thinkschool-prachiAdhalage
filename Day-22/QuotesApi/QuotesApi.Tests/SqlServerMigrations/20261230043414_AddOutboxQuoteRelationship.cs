using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Quotes.Tests.Integration.SqlServerMigrations
{
    /// <inheritdoc />
    public partial class AddOutboxQuoteRelationship : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "QuoteId",
                table: "OutboxMessages",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_QuoteId",
                table: "OutboxMessages",
                column: "QuoteId");

            migrationBuilder.AddForeignKey(
                name: "FK_OutboxMessages_Quotes_QuoteId",
                table: "OutboxMessages",
                column: "QuoteId",
                principalTable: "Quotes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Day 20: back-fill Day 19 rows. A QuoteCreated payload carries
            // "quoteId"; link the row only when that quote still exists (the
            // join does that). CASE guards against a payload that is not
            // valid JSON (JSON_VALUE would raise an error on it).
            migrationBuilder.Sql(
                """
                UPDATE m
                SET m.[QuoteId] = q.[Id]
                FROM [OutboxMessages] AS m
                INNER JOIN [Quotes] AS q
                    ON q.[Id] = TRY_CAST(CASE WHEN ISJSON(m.[Payload]) = 1
                                              THEN JSON_VALUE(m.[Payload], '$.quoteId') END AS int)
                WHERE m.[Type] = N'QuoteCreated' AND m.[QuoteId] IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OutboxMessages_Quotes_QuoteId",
                table: "OutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_QuoteId",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "QuoteId",
                table: "OutboxMessages");
        }
    }
}
