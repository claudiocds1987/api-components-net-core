using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApiComponents.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderPaymentModeAndConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "isSimulated",
                table: "Orders",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "mpPaymentId",
                table: "Orders",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "paymentMode",
                table: "Orders",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Simulated");

            migrationBuilder.AddColumn<byte[]>(
                name: "rowVersion",
                table: "Orders",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_preferenceId",
                table: "Orders",
                column: "preferenceId",
                unique: true,
                filter: "[preferenceId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDetails_productId",
                table: "OrderDetails",
                column: "productId");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderDetails_Products_productId",
                table: "OrderDetails",
                column: "productId",
                principalTable: "Products",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderDetails_Products_productId",
                table: "OrderDetails");

            migrationBuilder.DropIndex(
                name: "IX_Orders_preferenceId",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_OrderDetails_productId",
                table: "OrderDetails");

            migrationBuilder.DropColumn(
                name: "isSimulated",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "mpPaymentId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "paymentMode",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "rowVersion",
                table: "Orders");
        }
    }
}
