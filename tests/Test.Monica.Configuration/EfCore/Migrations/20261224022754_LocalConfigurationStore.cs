using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Test.Monica.Configuration.EfCore.Migrations
{
    /// <inheritdoc />
    public partial class LocalConfigurationStore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConfigurationDefinitionPublishers");

            migrationBuilder.DropTable(
                name: "ConfigurationDefinitionPublishHistories");

            migrationBuilder.DropTable(
                name: "ConfigurationDefinitions");

            migrationBuilder.DropColumn(
                name: "TargetKind",
                table: "ConfigurationValueHistories");

            migrationBuilder.DropColumn(
                name: "TargetSourceKey",
                table: "ConfigurationValueHistories");

            migrationBuilder.DropColumn(
                name: "TargetSourceKey",
                table: "ConfigurationSnapshotDocuments");

            migrationBuilder.DropColumn(
                name: "RolledBackTime",
                table: "ConfigurationMutationGroups");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ConfigurationMutationGroups");

            migrationBuilder.DropColumn(
                name: "SchemaVersion",
                table: "ConfigurationEffectiveValues");

            migrationBuilder.RenameColumn(
                name: "RolledBackGroupId",
                table: "ConfigurationMutationGroups",
                newName: "RevertsGroupId");

            migrationBuilder.AlterColumn<string>(
                name: "MutationGroupId",
                table: "ConfigurationValueHistories",
                type: "TEXT",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Json",
                table: "ConfigurationEffectiveValues",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldDefaultValue: "");

            migrationBuilder.AddForeignKey(
                name: "FK_ConfigurationValueHistories_ConfigurationMutationGroups_MutationGroupId",
                table: "ConfigurationValueHistories",
                column: "MutationGroupId",
                principalTable: "ConfigurationMutationGroups",
                principalColumn: "GroupId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ConfigurationValueHistories_ConfigurationMutationGroups_MutationGroupId",
                table: "ConfigurationValueHistories");

            migrationBuilder.RenameColumn(
                name: "RevertsGroupId",
                table: "ConfigurationMutationGroups",
                newName: "RolledBackGroupId");

            migrationBuilder.AlterColumn<string>(
                name: "MutationGroupId",
                table: "ConfigurationValueHistories",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldDefaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TargetKind",
                table: "ConfigurationValueHistories",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TargetSourceKey",
                table: "ConfigurationValueHistories",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TargetSourceKey",
                table: "ConfigurationSnapshotDocuments",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "RolledBackTime",
                table: "ConfigurationMutationGroups",
                type: "timestamp",
                precision: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "ConfigurationMutationGroups",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AlterColumn<string>(
                name: "Json",
                table: "ConfigurationEffectiveValues",
                type: "TEXT",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SchemaVersion",
                table: "ConfigurationEffectiveValues",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ConfigurationDefinitionPublishers",
                columns: table => new
                {
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    PublisherKey = table.Column<string>(type: "TEXT", maxLength: 191, nullable: false),
                    ObservationKind = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, defaultValue: ""),
                    PublisherVersion = table.Column<string>(type: "TEXT", nullable: true),
                    ReloadBehavior = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationDefinitionPublishers", x => new { x.DefinitionKey, x.PublisherKey });
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationDefinitionPublishHistories",
                columns: table => new
                {
                    HistoryId = table.Column<string>(type: "TEXT", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ChangeKind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ChangeSummaryJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: ""),
                    DefinitionRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    FromProject = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    NewSchemaHash = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    NewSchemaJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    NewSchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousSchemaHash = table.Column<string>(type: "TEXT", nullable: true),
                    PreviousSchemaJson = table.Column<string>(type: "TEXT", nullable: true),
                    PreviousSchemaVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    PublishedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false),
                    PublisherId = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublisherName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublisherVersion = table.Column<string>(type: "TEXT", nullable: true),
                    SectionPath = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationDefinitionPublishHistories", x => x.HistoryId);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationDefinitions",
                columns: table => new
                {
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ClrTypeName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    FromProject = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    ReloadBehavior = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    SchemaHash = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    SchemaJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    SectionPath = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationDefinitions", x => x.DefinitionKey);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationDefinitionPublishers_PublisherKey",
                table: "ConfigurationDefinitionPublishers",
                column: "PublisherKey");

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationDefinitionPublishHistories_DefinitionKey_DefinitionRevision",
                table: "ConfigurationDefinitionPublishHistories",
                columns: new[] { "DefinitionKey", "DefinitionRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationDefinitions_Category",
                table: "ConfigurationDefinitions",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationDefinitions_FromProject",
                table: "ConfigurationDefinitions",
                column: "FromProject");
        }
    }
}
