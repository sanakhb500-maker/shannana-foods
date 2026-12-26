using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IncomingOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "IncomingOrders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Source = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ExternalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExternalReference = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Number = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    PayloadHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CustomerName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    BusinessName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Area = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: true),
                    WhatsApp = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    CustomerNote = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncomingOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncomingOrderLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncomingOrderId = table.Column<int>(type: "int", nullable: false),
                    ExternalProductId = table.Column<int>(type: "int", nullable: true),
                    ProductSlug = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    ProductNameEn = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    CartonQuantity = table.Column<int>(type: "int", nullable: false),
                    UnitQuantity = table.Column<int>(type: "int", nullable: false),
                    UnitsPerCarton = table.Column<int>(type: "int", nullable: true),
                    TotalUnits = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncomingOrderLines", x => x.Id);
                    table.CheckConstraint("CK_IncomingOrderLine_Carton", "[UnitsPerCarton] IS NULL OR [UnitsPerCarton] > 0");
                    table.CheckConstraint("CK_IncomingOrderLine_Qty", "[CartonQuantity] >= 0 AND [UnitQuantity] >= 0 AND [TotalUnits] > 0");
                    table.ForeignKey(
                        name: "FK_IncomingOrderLines_IncomingOrders_IncomingOrderId",
                        column: x => x.IncomingOrderId,
                        principalTable: "IncomingOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IncomingOrderLines_IncomingOrderId",
                table: "IncomingOrderLines",
                column: "IncomingOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_IncomingOrders_ExternalId",
                table: "IncomingOrders",
                column: "ExternalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncomingOrders_Number",
                table: "IncomingOrders",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncomingOrders_Status_CreatedAt",
                table: "IncomingOrders",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncomingOrderLines");

            migrationBuilder.DropTable(
                name: "IncomingOrders");
        }
    }
}
