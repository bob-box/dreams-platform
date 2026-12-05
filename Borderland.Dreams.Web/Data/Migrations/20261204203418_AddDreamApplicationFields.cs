using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Borderland.Dreams.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDreamApplicationFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Description",
                table: "Dream");

            migrationBuilder.CreateTable(
                name: "DreamApplicationField",
                columns: table => new
                {
                    ID = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CloudID = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    HelpText = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    MaxCharacters = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DreamApplicationField", x => x.ID);
                    table.ForeignKey(
                        name: "FK_DreamApplicationField_Cloud_CloudID",
                        column: x => x.CloudID,
                        principalTable: "Cloud",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DreamApplicationAnswer",
                columns: table => new
                {
                    ID = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DreamID = table.Column<int>(type: "INTEGER", nullable: false),
                    FieldID = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DreamApplicationAnswer", x => x.ID);
                    table.ForeignKey(
                        name: "FK_DreamApplicationAnswer_DreamApplicationField_FieldID",
                        column: x => x.FieldID,
                        principalTable: "DreamApplicationField",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DreamApplicationAnswer_Dream_DreamID",
                        column: x => x.DreamID,
                        principalTable: "Dream",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DreamApplicationAnswer_DreamID_FieldID",
                table: "DreamApplicationAnswer",
                columns: new[] { "DreamID", "FieldID" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DreamApplicationAnswer_FieldID",
                table: "DreamApplicationAnswer",
                column: "FieldID");

            migrationBuilder.CreateIndex(
                name: "IX_DreamApplicationField_CloudID_DisplayOrder",
                table: "DreamApplicationField",
                columns: new[] { "CloudID", "DisplayOrder" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DreamApplicationAnswer");

            migrationBuilder.DropTable(
                name: "DreamApplicationField");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Dream",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}
