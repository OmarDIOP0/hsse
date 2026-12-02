using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HSSE.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class SignatureSeal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Seal",
                table: "ReadSignatures",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SealProvider",
                table: "ReadSignatures",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Seal",
                table: "ReadSignatures");

            migrationBuilder.DropColumn(
                name: "SealProvider",
                table: "ReadSignatures");
        }
    }
}
