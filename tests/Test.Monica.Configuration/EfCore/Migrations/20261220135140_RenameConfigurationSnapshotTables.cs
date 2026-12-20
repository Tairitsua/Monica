using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Test.Monica.Configuration.EfCore.Migrations
{
    /// <inheritdoc />
    public partial class RenameConfigurationSnapshotTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_ConfigurationUnifiedVersions",
                table: "ConfigurationUnifiedVersions");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ConfigurationUnifiedVersionDocuments",
                table: "ConfigurationUnifiedVersionDocuments");

            migrationBuilder.RenameTable(
                name: "ConfigurationUnifiedVersions",
                newName: "ConfigurationSnapshots");

            migrationBuilder.RenameTable(
                name: "ConfigurationUnifiedVersionDocuments",
                newName: "ConfigurationSnapshotDocuments");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationUnifiedVersions_MutationGroupId",
                table: "ConfigurationSnapshots",
                newName: "IX_ConfigurationSnapshots_MutationGroupId");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationUnifiedVersions_CreatedTime",
                table: "ConfigurationSnapshots",
                newName: "IX_ConfigurationSnapshots_CreatedTime");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationUnifiedVersionDocuments_DefinitionKey_Version",
                table: "ConfigurationSnapshotDocuments",
                newName: "IX_ConfigurationSnapshotDocuments_DefinitionKey_Version");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ConfigurationSnapshots",
                table: "ConfigurationSnapshots",
                column: "Version");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ConfigurationSnapshotDocuments",
                table: "ConfigurationSnapshotDocuments",
                columns: new[] { "Version", "DefinitionKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_ConfigurationSnapshots",
                table: "ConfigurationSnapshots");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ConfigurationSnapshotDocuments",
                table: "ConfigurationSnapshotDocuments");

            migrationBuilder.RenameTable(
                name: "ConfigurationSnapshots",
                newName: "ConfigurationUnifiedVersions");

            migrationBuilder.RenameTable(
                name: "ConfigurationSnapshotDocuments",
                newName: "ConfigurationUnifiedVersionDocuments");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationSnapshots_MutationGroupId",
                table: "ConfigurationUnifiedVersions",
                newName: "IX_ConfigurationUnifiedVersions_MutationGroupId");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationSnapshots_CreatedTime",
                table: "ConfigurationUnifiedVersions",
                newName: "IX_ConfigurationUnifiedVersions_CreatedTime");

            migrationBuilder.RenameIndex(
                name: "IX_ConfigurationSnapshotDocuments_DefinitionKey_Version",
                table: "ConfigurationUnifiedVersionDocuments",
                newName: "IX_ConfigurationUnifiedVersionDocuments_DefinitionKey_Version");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ConfigurationUnifiedVersions",
                table: "ConfigurationUnifiedVersions",
                column: "Version");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ConfigurationUnifiedVersionDocuments",
                table: "ConfigurationUnifiedVersionDocuments",
                columns: new[] { "Version", "DefinitionKey" });
        }
    }
}
