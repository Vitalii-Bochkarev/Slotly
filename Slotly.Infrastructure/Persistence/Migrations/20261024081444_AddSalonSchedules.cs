using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Slotly.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalonSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SalonScheduleExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    IsWorkingDay = table.Column<bool>(type: "boolean", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalonScheduleExceptions", x => x.Id);
                    table.CheckConstraint("CK_SalonScheduleExceptions_WorkingHours", "(\"IsWorkingDay\" AND \"StartTime\" IS NOT NULL AND \"EndTime\" IS NOT NULL AND \"StartTime\" < \"EndTime\" AND \"EndTime\" < TIME '24:00:00') OR (NOT \"IsWorkingDay\" AND \"StartTime\" IS NULL AND \"EndTime\" IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "SalonWorkSchedules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DayOfWeek = table.Column<int>(type: "integer", nullable: false),
                    IsWorkingDay = table.Column<bool>(type: "boolean", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalonWorkSchedules", x => x.Id);
                    table.CheckConstraint("CK_SalonWorkSchedules_DayOfWeek", "\"DayOfWeek\" BETWEEN 0 AND 6");
                    table.CheckConstraint("CK_SalonWorkSchedules_WorkingHours", "(\"IsWorkingDay\" AND \"StartTime\" IS NOT NULL AND \"EndTime\" IS NOT NULL AND \"StartTime\" < \"EndTime\" AND \"EndTime\" < TIME '24:00:00') OR (NOT \"IsWorkingDay\" AND \"StartTime\" IS NULL AND \"EndTime\" IS NULL)");
                });

            migrationBuilder.InsertData(
                table: "SalonWorkSchedules",
                columns: new[] { "Id", "DayOfWeek", "EndTime", "IsWorkingDay", "StartTime" },
                values: new object[,]
                {
                    { 1, 0, new TimeOnly(18, 0, 0), true, new TimeOnly(11, 0, 0) },
                    { 2, 1, new TimeOnly(20, 0, 0), true, new TimeOnly(10, 0, 0) },
                    { 3, 2, new TimeOnly(20, 0, 0), true, new TimeOnly(10, 0, 0) },
                    { 4, 3, new TimeOnly(20, 0, 0), true, new TimeOnly(10, 0, 0) },
                    { 5, 4, new TimeOnly(20, 0, 0), true, new TimeOnly(10, 0, 0) },
                    { 6, 5, new TimeOnly(20, 0, 0), true, new TimeOnly(10, 0, 0) },
                    { 7, 6, new TimeOnly(18, 0, 0), true, new TimeOnly(11, 0, 0) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalonScheduleExceptions_Date",
                table: "SalonScheduleExceptions",
                column: "Date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalonWorkSchedules_DayOfWeek",
                table: "SalonWorkSchedules",
                column: "DayOfWeek",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SalonScheduleExceptions");

            migrationBuilder.DropTable(
                name: "SalonWorkSchedules");
        }
    }
}
