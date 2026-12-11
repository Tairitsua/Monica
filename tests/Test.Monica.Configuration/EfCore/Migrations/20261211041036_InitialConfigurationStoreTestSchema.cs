using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Test.Monica.Configuration.EfCore.Migrations
{
    /// <inheritdoc />
    public partial class InitialConfigurationStoreTestSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ConfigurationDefinitionPublishers",
                columns: table => new
                {
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    PublisherKey = table.Column<string>(type: "TEXT", maxLength: 191, nullable: false),
                    PublisherVersion = table.Column<string>(type: "TEXT", nullable: true),
                    ObservationKind = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, defaultValue: ""),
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
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: ""),
                    SectionPath = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    FromProject = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Category = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ChangeKind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousSchemaVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    NewSchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousSchemaHash = table.Column<string>(type: "TEXT", nullable: true),
                    NewSchemaHash = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PreviousSchemaJson = table.Column<string>(type: "TEXT", nullable: true),
                    NewSchemaJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ChangeSummaryJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublisherId = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublisherName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    PublisherVersion = table.Column<string>(type: "TEXT", nullable: true),
                    PublishedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false)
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
                    SectionPath = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    ClrTypeName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    FromProject = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Category = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    SchemaHash = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ReloadBehavior = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    SchemaJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionRevision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationDefinitions", x => x.DefinitionKey);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationEffectiveValues",
                columns: table => new
                {
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Json = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    LastModifiedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false),
                    LastModifierId = table.Column<string>(type: "TEXT", nullable: true),
                    LastModifierName = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationEffectiveValues", x => x.DefinitionKey);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationMutationGroups",
                columns: table => new
                {
                    GroupId = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    DefinitionKeysJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    MutationCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false),
                    ModifierId = table.Column<string>(type: "TEXT", nullable: true),
                    ModifierName = table.Column<string>(type: "TEXT", nullable: true),
                    RolledBackTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: true),
                    RolledBackGroupId = table.Column<string>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationMutationGroups", x => x.GroupId);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationUnifiedVersionDocuments",
                columns: table => new
                {
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Category = table.Column<string>(type: "TEXT", nullable: true),
                    TargetSourceKey = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    RawJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationUnifiedVersionDocuments", x => new { x.Version, x.DefinitionKey });
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationUnifiedVersions",
                columns: table => new
                {
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MutationGroupId = table.Column<string>(type: "TEXT", nullable: true),
                    TriggerDefinitionKeysJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionKeysJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DefinitionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false),
                    ModifierId = table.Column<string>(type: "TEXT", nullable: true),
                    ModifierName = table.Column<string>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationUnifiedVersions", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "ConfigurationValueHistories",
                columns: table => new
                {
                    HistoryId = table.Column<string>(type: "TEXT", nullable: false),
                    DefinitionKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: ""),
                    LogicalPath = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ConfigurationPath = table.Column<string>(type: "TEXT", nullable: true),
                    TargetKind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    TargetSourceKey = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    MutationKind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    State = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    OldValueJson = table.Column<string>(type: "TEXT", nullable: true),
                    NewValueJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedTime = table.Column<DateTime>(type: "timestamp", precision: 6, nullable: false),
                    ModifierId = table.Column<string>(type: "TEXT", nullable: true),
                    ModifierName = table.Column<string>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    MutationGroupId = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfigurationValueHistories", x => x.HistoryId);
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

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationMutationGroups_CreatedTime",
                table: "ConfigurationMutationGroups",
                column: "CreatedTime");

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationUnifiedVersionDocuments_DefinitionKey_Version",
                table: "ConfigurationUnifiedVersionDocuments",
                columns: new[] { "DefinitionKey", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationUnifiedVersions_CreatedTime",
                table: "ConfigurationUnifiedVersions",
                column: "CreatedTime");

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationUnifiedVersions_MutationGroupId",
                table: "ConfigurationUnifiedVersions",
                column: "MutationGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationValueHistories_DefinitionKey_ModifiedTime",
                table: "ConfigurationValueHistories",
                columns: new[] { "DefinitionKey", "ModifiedTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ConfigurationValueHistories_MutationGroupId",
                table: "ConfigurationValueHistories",
                column: "MutationGroupId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConfigurationDefinitionPublishers");

            migrationBuilder.DropTable(
                name: "ConfigurationDefinitionPublishHistories");

            migrationBuilder.DropTable(
                name: "ConfigurationDefinitions");

            migrationBuilder.DropTable(
                name: "ConfigurationEffectiveValues");

            migrationBuilder.DropTable(
                name: "ConfigurationMutationGroups");

            migrationBuilder.DropTable(
                name: "ConfigurationUnifiedVersionDocuments");

            migrationBuilder.DropTable(
                name: "ConfigurationUnifiedVersions");

            migrationBuilder.DropTable(
                name: "ConfigurationValueHistories");
        }
    }
}
