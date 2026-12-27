using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PacksBranchesZones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ShipToAddressId",
                table: "SalesOrders",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PackSize",
                table: "Items",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PackUnitId",
                table: "Items",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShipToAddressId",
                table: "DeliveryNotes",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeliveryZoneId",
                table: "Customers",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DeliveryZones",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DeliveryDays = table.Column<int>(type: "int", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryZones", x => x.Id);
                    table.CheckConstraint("CK_DeliveryZone_Days", "[DeliveryDays] >= 0 AND [DeliveryDays] <= 127");
                });

            migrationBuilder.CreateTable(
                name: "CustomerAddresses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustomerId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ContactName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Phone2 = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    DeliveryZoneId = table.Column<int>(type: "int", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerAddresses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerAddresses_DeliveryZones_DeliveryZoneId",
                        column: x => x.DeliveryZoneId,
                        principalTable: "DeliveryZones",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesOrders_ShipToAddressId",
                table: "SalesOrders",
                column: "ShipToAddressId");

            migrationBuilder.CreateIndex(
                name: "IX_Items_PackUnitId",
                table: "Items",
                column: "PackUnitId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Item_Pack",
                table: "Items",
                sql: "([PackUnitId] IS NULL AND [PackSize] IS NULL) OR ([PackUnitId] IS NOT NULL AND [PackSize] IS NOT NULL AND [PackSize] > 0 AND [PackUnitId] <> [UnitId])");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryNotes_ShipToAddressId",
                table: "DeliveryNotes",
                column: "ShipToAddressId");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_DeliveryZoneId",
                table: "Customers",
                column: "DeliveryZoneId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_CustomerId_Name",
                table: "CustomerAddresses",
                columns: new[] { "CustomerId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_DeliveryZoneId",
                table: "CustomerAddresses",
                column: "DeliveryZoneId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_Phone",
                table: "CustomerAddresses",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerAddresses_Phone2",
                table: "CustomerAddresses",
                column: "Phone2");

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryZones_Code",
                table: "DeliveryZones",
                column: "Code",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Customers_DeliveryZones_DeliveryZoneId",
                table: "Customers",
                column: "DeliveryZoneId",
                principalTable: "DeliveryZones",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_DeliveryNotes_CustomerAddresses_ShipToAddressId",
                table: "DeliveryNotes",
                column: "ShipToAddressId",
                principalTable: "CustomerAddresses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Items_Units_PackUnitId",
                table: "Items",
                column: "PackUnitId",
                principalTable: "Units",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesOrders_CustomerAddresses_ShipToAddressId",
                table: "SalesOrders",
                column: "ShipToAddressId",
                principalTable: "CustomerAddresses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Customers_DeliveryZones_DeliveryZoneId",
                table: "Customers");

            migrationBuilder.DropForeignKey(
                name: "FK_DeliveryNotes_CustomerAddresses_ShipToAddressId",
                table: "DeliveryNotes");

            migrationBuilder.DropForeignKey(
                name: "FK_Items_Units_PackUnitId",
                table: "Items");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesOrders_CustomerAddresses_ShipToAddressId",
                table: "SalesOrders");

            migrationBuilder.DropTable(
                name: "CustomerAddresses");

            migrationBuilder.DropTable(
                name: "DeliveryZones");

            migrationBuilder.DropIndex(
                name: "IX_SalesOrders_ShipToAddressId",
                table: "SalesOrders");

            migrationBuilder.DropIndex(
                name: "IX_Items_PackUnitId",
                table: "Items");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Item_Pack",
                table: "Items");

            migrationBuilder.DropIndex(
                name: "IX_DeliveryNotes_ShipToAddressId",
                table: "DeliveryNotes");

            migrationBuilder.DropIndex(
                name: "IX_Customers_DeliveryZoneId",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "ShipToAddressId",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "PackSize",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "PackUnitId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "ShipToAddressId",
                table: "DeliveryNotes");

            migrationBuilder.DropColumn(
                name: "DeliveryZoneId",
                table: "Customers");
        }
    }
}
