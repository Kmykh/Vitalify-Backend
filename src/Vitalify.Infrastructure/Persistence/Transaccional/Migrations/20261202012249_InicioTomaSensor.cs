using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vitalify.Infrastructure.Persistence.Transaccional.Migrations
{
    /// <inheritdoc />
    public partial class InicioTomaSensor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "toma_iniciada_en",
                schema: "vitalify",
                table: "asignacion_dispositivo",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo",
                type: "uuid",
                nullable: true);

            // Escrito a mano: las asignaciones que ya existían empezaron a tomar datos al vincular (antes no había este
            // paso), así que su toma se da por iniciada en ese momento y por quien vinculó.
            migrationBuilder.Sql(
                "UPDATE vitalify.asignacion_dispositivo SET toma_iniciada_en = asignado_en, toma_iniciada_por = asignado_por;");

            migrationBuilder.CreateIndex(
                name: "ix_asignacion_dispositivo_toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo",
                column: "toma_iniciada_por");

            migrationBuilder.AddForeignKey(
                name: "fk_asignacion_dispositivo_usuario_toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo",
                column: "toma_iniciada_por",
                principalSchema: "vitalify",
                principalTable: "usuario",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_asignacion_dispositivo_usuario_toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo");

            migrationBuilder.DropIndex(
                name: "ix_asignacion_dispositivo_toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo");

            migrationBuilder.DropColumn(
                name: "toma_iniciada_en",
                schema: "vitalify",
                table: "asignacion_dispositivo");

            migrationBuilder.DropColumn(
                name: "toma_iniciada_por",
                schema: "vitalify",
                table: "asignacion_dispositivo");
        }
    }
}
