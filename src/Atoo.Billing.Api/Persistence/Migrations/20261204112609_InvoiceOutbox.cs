using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.Billing.Api.Persistence.Migrations
{
    /// <summary>
    /// Étape 1, point 6 : outbox des messages publiés, coordonnées du
    /// voyageur (pour l'envoi de la facture), identifiant propre à chaque
    /// avoir (pour son PDF).
    /// </summary>
    public partial class InvoiceOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "credit_note_id",
                table: "invoice",
                type: "uuid",
                nullable: true);

            // Les avoirs déjà émis reçoivent leur identifiant de document.
            // Leur PDF devient ainsi téléchargeable, comme celui des suivants.
            migrationBuilder.Sql("UPDATE invoice SET credit_note_id = gen_random_uuid() WHERE credit_note_number IS NOT NULL;");

            // Un avoir a toujours les deux : son numéro et son identifiant.
            migrationBuilder.AddCheckConstraint(
                name: "ck_invoice_credit_note",
                table: "invoice",
                sql: "(credit_note_id IS NULL) = (credit_note_number IS NULL)");

            migrationBuilder.AddColumn<string>(
                name: "guest_email",
                table: "folio",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guest_phone",
                table: "folio",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "outbox_events",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exchange = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    routing_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_events", x => x.message_id);
                    table.CheckConstraint("ck_outbox_attempts", "attempts >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_credit_note_id",
                table: "invoice",
                column: "credit_note_id",
                unique: true,
                filter: "credit_note_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_events_created_at",
                table: "outbox_events",
                column: "created_at",
                filter: "published_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_events");

            migrationBuilder.DropIndex(
                name: "ix_invoice_credit_note_id",
                table: "invoice");

            migrationBuilder.DropCheckConstraint(
                name: "ck_invoice_credit_note",
                table: "invoice");

            migrationBuilder.DropColumn(
                name: "credit_note_id",
                table: "invoice");

            migrationBuilder.DropColumn(
                name: "guest_email",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "guest_phone",
                table: "folio");
        }
    }
}
