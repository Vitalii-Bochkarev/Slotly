using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Slotly.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,");

            migrationBuilder.CreateTable(
                name: "Bookings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MasterId = table.Column<int>(type: "integer", nullable: false),
                    ServiceId = table.Column<int>(type: "integer", nullable: false),
                    ClientName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ClientPhone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bookings", x => x.Id);
                    table.CheckConstraint("CK_Bookings_Client", "length(trim(\"ClientName\")) >= 2 AND length(trim(\"ClientPhone\")) >= 7");
                    table.CheckConstraint("CK_Bookings_Date", "\"Date\" > DATE '0001-01-01' AND \"Date\" < DATE '9999-12-31'");
                    table.CheckConstraint("CK_Bookings_Hours", "\"StartTime\" < \"EndTime\" AND \"EndTime\" < TIME '24:00:00'");
                    table.CheckConstraint("CK_Bookings_StartGrid", "EXTRACT(MINUTE FROM \"StartTime\") IN (0, 30) AND EXTRACT(SECOND FROM \"StartTime\") = 0");
                    table.CheckConstraint("CK_Bookings_Status", "\"Status\" IN (0, 1, 2)");
                    table.ForeignKey(
                        name: "FK_Bookings_Masters_MasterId",
                        column: x => x.MasterId,
                        principalTable: "Masters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Bookings_Services_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "Services",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Date + time without time zone даёт timestamp without time zone: ему соответствует tsrange.
            // [) разрешает соседние 10:00–11:00 и 11:00–12:00. Статусы 0/2 блокируют время, 1 — нет.
            // GiST проверяет конфликт с незавершёнными конкурентными INSERT на стороне PostgreSQL,
            // поэтому ограничение работает между разными процессами API, независимо от предварительного SELECT.
            migrationBuilder.Sql("""
                ALTER TABLE "Bookings"
                ADD CONSTRAINT "EX_Bookings_MasterTime"
                EXCLUDE USING gist (
                    "MasterId" WITH =,
                    (tsrange("Date" + "StartTime", "Date" + "EndTime", '[)')) WITH &&
                ) WHERE ("Status" IN (0, 2));
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_Date_Status",
                table: "Bookings",
                columns: new[] { "Date", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_MasterId_Date_Status",
                table: "Bookings",
                columns: new[] { "MasterId", "Date", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_ServiceId",
                table: "Bookings",
                column: "ServiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Bookings");

            // Расширение может использоваться другими объектами базы. Откат удаляет только нашу таблицу
            // вместе с её constraint/индексами, но не удаляет общее btree_gist и чужие зависимости.
        }
    }
}
