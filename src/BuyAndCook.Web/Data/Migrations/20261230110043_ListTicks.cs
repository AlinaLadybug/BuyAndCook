using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuyAndCook.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class ListTicks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ListTicks",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Product = table.Column<string>(type: "text", nullable: false),
                    Unit = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListTicks", x => new { x.UserId, x.Product, x.Unit });
                    table.ForeignKey(
                        name: "FK_ListTicks_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ListTicks");
        }
    }
}
