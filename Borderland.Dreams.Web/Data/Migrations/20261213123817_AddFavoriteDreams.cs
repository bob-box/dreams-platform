using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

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
                    ID = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DreamID = table.Column<int>(type: "integer", nullable: false),
                    UserID = table.Column<string>(type: "text", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
