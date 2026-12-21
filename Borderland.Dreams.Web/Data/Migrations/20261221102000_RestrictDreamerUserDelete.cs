using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Borderland.Dreams.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class RestrictDreamerUserDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Dreamer_AspNetUsers_UserID",
                table: "Dreamer");

            migrationBuilder.AddForeignKey(
                name: "FK_Dreamer_AspNetUsers_UserID",
                table: "Dreamer",
                column: "UserID",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Dreamer_AspNetUsers_UserID",
                table: "Dreamer");

            migrationBuilder.AddForeignKey(
                name: "FK_Dreamer_AspNetUsers_UserID",
                table: "Dreamer",
                column: "UserID",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
