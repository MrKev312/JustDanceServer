using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustDanceServer.Migrations
{
    /// <inheritdoc />
    public partial class PlayerBlocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlayerBlocks",
                columns: table => new
                {
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BlockedProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerBlocks", x => new { x.ProfileId, x.BlockedProfileId });
                    table.ForeignKey(
                        name: "FK_PlayerBlocks_Profiles_BlockedProfileId",
                        column: x => x.BlockedProfileId,
                        principalTable: "Profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PlayerBlocks_Profiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "Profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerBlocks_BlockedProfileId",
                table: "PlayerBlocks",
                column: "BlockedProfileId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerBlocks");
        }
    }
}
