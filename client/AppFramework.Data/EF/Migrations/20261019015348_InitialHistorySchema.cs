using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppFramework.Data.EF.Migrations
{
    /// <inheritdoc />
    public partial class InitialHistorySchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HistoryRecordDatas",
                columns: table => new
                {
                    HistoryRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: true),
                    PayloadFilePath = table.Column<string>(type: "TEXT", nullable: true),
                    PayloadVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ScreenshotChartPng = table.Column<byte[]>(type: "BLOB", nullable: true),
                    ScreenshotPanelPng = table.Column<byte[]>(type: "BLOB", nullable: true),
                    ChartFilePath = table.Column<string>(type: "TEXT", nullable: true),
                    PanelFilePath = table.Column<string>(type: "TEXT", nullable: true),
                    CreateTime = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HistoryRecordDatas", x => x.HistoryRecordId);
                });

            migrationBuilder.CreateTable(
                name: "HistoryRecords",
                columns: table => new
                {
                    HistoryRecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Result = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultLevel = table.Column<string>(type: "TEXT", nullable: false),
                    SerialNumber = table.Column<string>(type: "TEXT", nullable: false),
                    WorkStationNumber = table.Column<string>(type: "TEXT", nullable: false),
                    ArchiveName = table.Column<string>(type: "TEXT", nullable: false),
                    RecordTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RunTimeSeconds = table.Column<double>(type: "REAL", nullable: false),
                    TestFileSavePath = table.Column<string>(type: "TEXT", nullable: false),
                    ModuleId = table.Column<string>(type: "TEXT", nullable: false),
                    OperatorName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HistoryRecords", x => x.HistoryRecordId);
                });

            migrationBuilder.CreateTable(
                name: "StatisticsCounters",
                columns: table => new
                {
                    ShiftKind = table.Column<int>(type: "INTEGER", nullable: false),
                    OkCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NgCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NaCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatisticsCounters", x => x.ShiftKind);
                });

            migrationBuilder.CreateTable(
                name: "StatisticsDailyBuckets",
                columns: table => new
                {
                    BucketDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ShiftKind = table.Column<int>(type: "INTEGER", nullable: false),
                    OkCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NgCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NaCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatisticsDailyBuckets", x => new { x.BucketDate, x.ShiftKind });
                });

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecordData_CreateTime_Desc",
                table: "HistoryRecordDatas",
                column: "CreateTime",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_ArchiveName",
                table: "HistoryRecords",
                column: "ArchiveName");

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_ModuleId",
                table: "HistoryRecords",
                column: "ModuleId");

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_OperatorName",
                table: "HistoryRecords",
                column: "OperatorName");

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_RecordTime_Desc",
                table: "HistoryRecords",
                column: "RecordTime",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_SerialNumber",
                table: "HistoryRecords",
                column: "SerialNumber");

            migrationBuilder.CreateIndex(
                name: "IX_HistoryRecord_Station_RecordTime",
                table: "HistoryRecords",
                columns: new[] { "WorkStationNumber", "RecordTime" });

            migrationBuilder.CreateIndex(
                name: "IX_StatisticsDailyBuckets_BucketDate",
                table: "StatisticsDailyBuckets",
                column: "BucketDate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HistoryRecordDatas");

            migrationBuilder.DropTable(
                name: "HistoryRecords");

            migrationBuilder.DropTable(
                name: "StatisticsCounters");

            migrationBuilder.DropTable(
                name: "StatisticsDailyBuckets");
        }
    }
}
