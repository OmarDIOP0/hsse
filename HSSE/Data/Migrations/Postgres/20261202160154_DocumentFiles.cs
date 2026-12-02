using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HSSE.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class DocumentFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DocumentId",
                table: "StoredFiles",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoredFiles_DocumentId",
                table: "StoredFiles",
                column: "DocumentId");

            migrationBuilder.AddForeignKey(
                name: "FK_StoredFiles_Documents_DocumentId",
                table: "StoredFiles",
                column: "DocumentId",
                principalTable: "Documents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StoredFiles_Documents_DocumentId",
                table: "StoredFiles");

            migrationBuilder.DropIndex(
                name: "IX_StoredFiles_DocumentId",
                table: "StoredFiles");

            migrationBuilder.DropColumn(
                name: "DocumentId",
                table: "StoredFiles");
        }
    }
}
