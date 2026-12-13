using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Borderland.Dreams.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFavoriteDreams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FavoriteDream",
                columns: table => new
                {
                    ID = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DreamID = table.Column<int>(type: "INTEGER", nullable: false),
                    UserID = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FavoriteDream", x => x.ID);
                    table.ForeignKey(
                        name: "FK_FavoriteDream_AspNetUsers_UserID",
                        column: x => x.UserID,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FavoriteDream_Dream_DreamID",
                        column: x => x.DreamID,
                        principalTable: "Dream",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FavoriteDream_DreamID",
                table: "FavoriteDream",
                column: "DreamID");

            migrationBuilder.CreateIndex(
                name: "IX_FavoriteDream_UserID_CreatedAtUtc",
                table: "FavoriteDream",
                columns: new[] { "UserID", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FavoriteDream_UserID_DreamID",
                table: "FavoriteDream",
                columns: new[] { "UserID", "DreamID" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FavoriteDream");
        }
    }
}
