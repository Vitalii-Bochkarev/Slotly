using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotly.Infrastructure.Persistence.Migrations
{
    /// <summary>Запрещает каскадное удаление назначений при окончательном удалении услуги.</summary>
    public partial class RestrictServiceAssignmentsDeletion : Migration
    {
        /// <summary>Заменяет только внешний ключ ServiceId на RESTRICT, сохраняя существующие данные.</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MasterServices_Services_ServiceId",
                table: "MasterServices");

            migrationBuilder.AddForeignKey(
                name: "FK_MasterServices_Services_ServiceId",
                table: "MasterServices",
                column: "ServiceId",
                principalTable: "Services",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <summary>Возвращает прежнее поведение внешнего ключа при явном откате миграции.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MasterServices_Services_ServiceId",
                table: "MasterServices");

            migrationBuilder.AddForeignKey(
                name: "FK_MasterServices_Services_ServiceId",
                table: "MasterServices",
                column: "ServiceId",
                principalTable: "Services",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
