using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.Billing.Api.Persistence.Migrations
{
    /// <summary>
    /// Passage aux messages RabbitMQ : identité de la réservation et état du
    /// séjour sur le compte, réservation sans compte voyageur possible, attente
    /// des paiements arrivés avant la confirmation, et boîte de réception
    /// (chaque message traité une seule fois).
    /// </summary>
    public partial class MessagesInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "guest_id",
                table: "invoice",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "guest_id",
                table: "folio",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                table: "folio",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checked_in_at",
                table: "folio",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checked_out_at",
                table: "folio",
                type: "timestamp with time zone",
                nullable: true);

            // Comptes déjà présents (données locales de développement seulement) :
            // chacun reçoit un identifiant distinct, sinon l'index unique plus bas
            // échouerait, et l'état « confirmé ». Les valeurs par défaut ne
            // servent qu'à ce remplissage : elles sont retirées aussitôt, le
            // code fournit toujours les deux colonnes.
            migrationBuilder.AddColumn<Guid>(
                name: "reservation_id",
                table: "folio",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.AddColumn<string>(
                name: "stay_status",
                table: "folio",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Confirmed");

            migrationBuilder.Sql("ALTER TABLE folio ALTER COLUMN reservation_id DROP DEFAULT, ALTER COLUMN stay_status DROP DEFAULT;");

            migrationBuilder.CreateTable(
                name: "early_movement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    provider = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    provider_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_early_movement", x => x.id);
                    table.CheckConstraint("ck_early_movement_amount", "amount > 0 AND amount <= 1000000000");
                });

            migrationBuilder.CreateTable(
                name: "processed_messages",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    handler = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_processed_messages", x => new { x.message_id, x.handler });
                });

            migrationBuilder.CreateIndex(
                name: "ix_folio_reservation_id",
                table: "folio",
                column: "reservation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_early_movement_reservation_id",
                table: "early_movement",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_early_movement_source_key",
                table: "early_movement",
                column: "source_key",
                unique: true);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Le retour arrière échoue s'il existe des comptes ou factures sans
        /// voyageur (guest_id vide) : c'est voulu, on ne les invente pas.
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "early_movement");

            migrationBuilder.DropTable(
                name: "processed_messages");

            migrationBuilder.DropIndex(
                name: "ix_folio_reservation_id",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "checked_in_at",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "checked_out_at",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "reservation_id",
                table: "folio");

            migrationBuilder.DropColumn(
                name: "stay_status",
                table: "folio");

            migrationBuilder.AlterColumn<Guid>(
                name: "guest_id",
                table: "invoice",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "guest_id",
                table: "folio",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
