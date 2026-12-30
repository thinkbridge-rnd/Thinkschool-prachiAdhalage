using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotesApi.Migrations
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
                type: "INTEGER",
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
            // FK would refuse anything else). CASE guards against a payload
            // that is not valid JSON (json_extract would fail on it).
            migrationBuilder.Sql(
                """
                UPDATE "OutboxMessages"
                SET "QuoteId" = CAST(CASE WHEN json_valid("Payload") THEN json_extract("Payload", '$.quoteId') END AS INTEGER)
                WHERE "Type" = 'QuoteCreated'
                  AND "QuoteId" IS NULL
                  AND EXISTS (
                      SELECT 1 FROM "Quotes" AS q
                      WHERE q."Id" = CAST(CASE WHEN json_valid("OutboxMessages"."Payload")
                                               THEN json_extract("OutboxMessages"."Payload", '$.quoteId') END AS INTEGER));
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
