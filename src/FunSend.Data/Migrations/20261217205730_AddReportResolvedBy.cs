using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FunSend.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReportResolvedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ResolvedById",
                table: "Reports",
                type: "nvarchar(450)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Reports_ResolvedById",
                table: "Reports",
                column: "ResolvedById");

            migrationBuilder.AddForeignKey(
                name: "FK_Reports_AspNetUsers_ResolvedById",
                table: "Reports",
                column: "ResolvedById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Reports_AspNetUsers_ResolvedById",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Reports_ResolvedById",
                table: "Reports");

            migrationBuilder.DropColumn(
                name: "ResolvedById",
                table: "Reports");
        }
    }
}
