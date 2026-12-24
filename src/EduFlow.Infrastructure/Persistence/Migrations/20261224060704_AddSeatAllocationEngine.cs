using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSeatAllocationEngine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApplicantCategory",
                table: "AdmissionApplications",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CategoryVerified",
                table: "AdmissionApplications",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CategoryVerifiedByUserId",
                table: "AdmissionApplications",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CategoryVerifiedUtc",
                table: "AdmissionApplications",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MeritScore",
                table: "AdmissionApplications",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_AdmissionApplications_ApplicationId_CourseId",
                table: "AdmissionApplications",
                columns: new[] { "ApplicationId", "CourseId" });

            migrationBuilder.CreateTable(
                name: "AllocationRuns",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CourseId = table.Column<int>(type: "int", nullable: false),
                    TriggeredByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    StartedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    SeatPlanVersion = table.Column<byte[]>(type: "binary(8)", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    InputFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InputSnapshotSummary = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ResultSummary = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EligibleCount = table.Column<int>(type: "int", nullable: false),
                    AllocatedCount = table.Column<int>(type: "int", nullable: false),
                    WaitlistedCount = table.Column<int>(type: "int", nullable: false),
                    VacantSeatCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationRuns", x => x.RunId);
                    table.CheckConstraint("CK_AllocationRuns_CompletedAfterStarted", "[CompletedUtc] >= [StartedUtc]");
                    table.CheckConstraint("CK_AllocationRuns_Counts", "[EligibleCount] >= 0 AND [AllocatedCount] >= 0 AND [WaitlistedCount] >= 0 AND [VacantSeatCount] >= 0");
                    table.CheckConstraint("CK_AllocationRuns_Mode", "[Mode] IN ('Committed', 'Promotion')");
                    table.ForeignKey(
                        name: "FK_AllocationRuns_AspNetUsers_TriggeredByUserId",
                        column: x => x.TriggeredByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationRuns_Courses_CourseId",
                        column: x => x.CourseId,
                        principalTable: "Courses",
                        principalColumn: "CourseId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CourseSeatPlans",
                columns: table => new
                {
                    CourseId = table.Column<int>(type: "int", nullable: false),
                    TotalSeats = table.Column<int>(type: "int", nullable: false),
                    OpenSeats = table.Column<int>(type: "int", nullable: false),
                    OBCSeats = table.Column<int>(type: "int", nullable: false),
                    SCSeats = table.Column<int>(type: "int", nullable: false),
                    STSeats = table.Column<int>(type: "int", nullable: false),
                    EWSSeats = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourseSeatPlans", x => x.CourseId);
                    table.CheckConstraint("CK_CourseSeatPlans_NonnegativeSeats", "[TotalSeats] >= 0 AND [OpenSeats] >= 0 AND [OBCSeats] >= 0 AND [SCSeats] >= 0 AND [STSeats] >= 0 AND [EWSSeats] >= 0");
                    table.CheckConstraint("CK_CourseSeatPlans_TotalSeatsMatchPools", "[TotalSeats] = [OpenSeats] + [OBCSeats] + [SCSeats] + [STSeats] + [EWSSeats]");
                    table.ForeignKey(
                        name: "FK_CourseSeatPlans_Courses_CourseId",
                        column: x => x.CourseId,
                        principalTable: "Courses",
                        principalColumn: "CourseId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql(
                "INSERT INTO [CourseSeatPlans] ([CourseId], [TotalSeats], [OpenSeats], [OBCSeats], [SCSeats], [STSeats], [EWSSeats]) " +
                "SELECT [CourseId], 0, 0, 0, 0, 0, 0 FROM [Courses]");

            migrationBuilder.CreateTable(
                name: "AllocationPromotionAudit",
                columns: table => new
                {
                    AuditId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    CourseId = table.Column<int>(type: "int", nullable: false),
                    ReleasedApplicationId = table.Column<long>(type: "bigint", nullable: false),
                    PromotedApplicationId = table.Column<long>(type: "bigint", nullable: false),
                    SeatPool = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    PriorWaitlistRank = table.Column<int>(type: "int", nullable: false),
                    ActorUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PromotedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationPromotionAudit", x => x.AuditId);
                    table.CheckConstraint("CK_AllocationPromotionAudit_PriorWaitlistRank", "[PriorWaitlistRank] > 0");
                    table.CheckConstraint("CK_AllocationPromotionAudit_SeatPool", "[SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                    table.ForeignKey(
                        name: "FK_AllocationPromotionAudit_AdmissionApplications_PromotedApplicationId",
                        column: x => x.PromotedApplicationId,
                        principalTable: "AdmissionApplications",
                        principalColumn: "ApplicationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationPromotionAudit_AdmissionApplications_ReleasedApplicationId",
                        column: x => x.ReleasedApplicationId,
                        principalTable: "AdmissionApplications",
                        principalColumn: "ApplicationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationPromotionAudit_AllocationRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "AllocationRuns",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationPromotionAudit_AspNetUsers_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationPromotionAudit_Courses_CourseId",
                        column: x => x.CourseId,
                        principalTable: "Courses",
                        principalColumn: "CourseId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AllocationRunItems",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    ApplicationId = table.Column<long>(type: "bigint", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    MeritScore = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    RankingTimestampUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OverallMeritRank = table.Column<int>(type: "int", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    SeatPool = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    OpenWaitlistRank = table.Column<int>(type: "int", nullable: true),
                    CategoryWaitlistRank = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllocationRunItems", x => new { x.RunId, x.ApplicationId });
                    table.CheckConstraint("CK_AllocationRunItems_Category", "[Category] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");
                    table.CheckConstraint("CK_AllocationRunItems_MeritScore", "[MeritScore] >= 0 AND [MeritScore] <= 100");
                    table.CheckConstraint("CK_AllocationRunItems_Outcome", "[Outcome] IN ('Allocated', 'Waitlisted', 'Released')");
                    table.CheckConstraint("CK_AllocationRunItems_PositiveRanks", "[OverallMeritRank] > 0 AND ([OpenWaitlistRank] IS NULL OR [OpenWaitlistRank] > 0) AND ([CategoryWaitlistRank] IS NULL OR [CategoryWaitlistRank] > 0)");
                    table.CheckConstraint("CK_AllocationRunItems_SeatPool", "[SeatPool] IS NULL OR [SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                    table.ForeignKey(
                        name: "FK_AllocationRunItems_AdmissionApplications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "AdmissionApplications",
                        principalColumn: "ApplicationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AllocationRunItems_AllocationRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "AllocationRuns",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ApplicationAllocations",
                columns: table => new
                {
                    ApplicationId = table.Column<long>(type: "bigint", nullable: false),
                    CourseId = table.Column<int>(type: "int", nullable: false),
                    ApplicantCategory = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    SeatPool = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    OverallMeritRank = table.Column<int>(type: "int", nullable: false),
                    OpenWaitlistRank = table.Column<int>(type: "int", nullable: true),
                    CategoryWaitlistRank = table.Column<int>(type: "int", nullable: true),
                    LastRunId = table.Column<long>(type: "bigint", nullable: true),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    OfferDeadlineUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OfferResponse = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationAllocations", x => x.ApplicationId);
                    table.CheckConstraint("CK_ApplicationAllocations_ApplicantCategory", "[ApplicantCategory] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");
                    table.CheckConstraint("CK_ApplicationAllocations_OfferResponse", "[OfferResponse] IS NULL OR [OfferResponse] IN ('Pending', 'Accepted', 'Declined', 'Expired')");
                    table.CheckConstraint("CK_ApplicationAllocations_OfferState", "([Outcome] = 'Allocated' AND [SeatPool] IS NOT NULL AND [OfferDeadlineUtc] IS NOT NULL AND [OfferResponse] IN ('Pending', 'Accepted')) OR ([Outcome] = 'Waitlisted' AND [SeatPool] IS NULL AND [OfferDeadlineUtc] IS NULL AND [OfferResponse] IS NULL) OR ([Outcome] = 'Released' AND [SeatPool] IS NULL)");
                    table.CheckConstraint("CK_ApplicationAllocations_Outcome", "[Outcome] IN ('Allocated', 'Waitlisted', 'Released')");
                    table.CheckConstraint("CK_ApplicationAllocations_PositiveRanks", "[OverallMeritRank] > 0 AND ([OpenWaitlistRank] IS NULL OR [OpenWaitlistRank] > 0) AND ([CategoryWaitlistRank] IS NULL OR [CategoryWaitlistRank] > 0)");
                    table.CheckConstraint("CK_ApplicationAllocations_SeatPool", "[SeatPool] IS NULL OR [SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                    table.CheckConstraint("CK_ApplicationAllocations_WaitlistRanks", "([Outcome] <> 'Waitlisted' AND [OpenWaitlistRank] IS NULL AND [CategoryWaitlistRank] IS NULL) OR ([Outcome] = 'Waitlisted' AND [OpenWaitlistRank] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ApplicationAllocations_AdmissionApplications_ApplicationId_CourseId",
                        columns: x => new { x.ApplicationId, x.CourseId },
                        principalTable: "AdmissionApplications",
                        principalColumns: new[] { "ApplicationId", "CourseId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ApplicationAllocations_AllocationRuns_LastRunId",
                        column: x => x.LastRunId,
                        principalTable: "AllocationRuns",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ApplicationAllocations_Courses_CourseId",
                        column: x => x.CourseId,
                        principalTable: "Courses",
                        principalColumn: "CourseId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionApplications_CategoryVerifiedByUserId",
                table: "AdmissionApplications",
                column: "CategoryVerifiedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionApplications_CourseId_Status_MeritScore_SubmittedUtc_ApplicationId",
                table: "AdmissionApplications",
                columns: new[] { "CourseId", "Status", "MeritScore", "SubmittedUtc", "ApplicationId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdmissionApplications_ApplicantCategory",
                table: "AdmissionApplications",
                sql: "[ApplicantCategory] IS NULL OR [ApplicantCategory] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdmissionApplications_CategoryReviewerPair",
                table: "AdmissionApplications",
                sql: "([CategoryVerifiedByUserId] IS NULL AND [CategoryVerifiedUtc] IS NULL) OR ([CategoryVerifiedByUserId] IS NOT NULL AND [CategoryVerifiedUtc] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdmissionApplications_MeritScore",
                table: "AdmissionApplications",
                sql: "[MeritScore] IS NULL OR ([MeritScore] >= 0 AND [MeritScore] <= 100)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AdmissionApplications_VerifiedCategoryAndScore",
                table: "AdmissionApplications",
                sql: "[CategoryVerified] = 0 OR ([ApplicantCategory] IS NOT NULL AND [MeritScore] IS NOT NULL AND [CategoryVerifiedByUserId] IS NOT NULL AND [CategoryVerifiedUtc] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationPromotionAudit_ActorUserId",
                table: "AllocationPromotionAudit",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationPromotionAudit_CourseId_PromotedUtc",
                table: "AllocationPromotionAudit",
                columns: new[] { "CourseId", "PromotedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationPromotionAudit_PromotedApplicationId",
                table: "AllocationPromotionAudit",
                column: "PromotedApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationPromotionAudit_ReleasedApplicationId",
                table: "AllocationPromotionAudit",
                column: "ReleasedApplicationId");

            migrationBuilder.CreateIndex(
                name: "UX_AllocationPromotionAudit_RunId_PromotedApplicationId",
                table: "AllocationPromotionAudit",
                columns: new[] { "RunId", "PromotedApplicationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AllocationRunItems_ApplicationId_RunId",
                table: "AllocationRunItems",
                columns: new[] { "ApplicationId", "RunId" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationRuns_CourseId_StartedUtc",
                table: "AllocationRuns",
                columns: new[] { "CourseId", "StartedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AllocationRuns_TriggeredByUserId",
                table: "AllocationRuns",
                column: "TriggeredByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_AllocationRuns_CourseId_IdempotencyKey",
                table: "AllocationRuns",
                columns: new[] { "CourseId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAllocations_ApplicationId_CourseId",
                table: "ApplicationAllocations",
                columns: new[] { "ApplicationId", "CourseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAllocations_CourseId_Outcome_Category_CategoryWaitlistRank",
                table: "ApplicationAllocations",
                columns: new[] { "CourseId", "Outcome", "ApplicantCategory", "CategoryWaitlistRank" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAllocations_CourseId_Outcome_SeatPool_OpenWaitlistRank",
                table: "ApplicationAllocations",
                columns: new[] { "CourseId", "Outcome", "SeatPool", "OpenWaitlistRank" });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationAllocations_LastRunId",
                table: "ApplicationAllocations",
                column: "LastRunId");

            migrationBuilder.CreateIndex(
                name: "UX_ApplicationAllocations_CourseId_OpenWaitlistRank",
                table: "ApplicationAllocations",
                columns: new[] { "CourseId", "OpenWaitlistRank" },
                unique: true,
                filter: "[Outcome] = 'Waitlisted' AND [OpenWaitlistRank] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ApplicationAllocations_CourseId_Category_CategoryWaitlistRank",
                table: "ApplicationAllocations",
                columns: new[] { "CourseId", "ApplicantCategory", "CategoryWaitlistRank" },
                unique: true,
                filter: "[Outcome] = 'Waitlisted' AND [CategoryWaitlistRank] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_AdmissionApplications_AspNetUsers_CategoryVerifiedByUserId",
                table: "AdmissionApplications",
                column: "CategoryVerifiedByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AdmissionApplications_AspNetUsers_CategoryVerifiedByUserId",
                table: "AdmissionApplications");

            migrationBuilder.DropTable(
                name: "AllocationPromotionAudit");

            migrationBuilder.DropTable(
                name: "AllocationRunItems");

            migrationBuilder.DropTable(
                name: "ApplicationAllocations");

            migrationBuilder.DropTable(
                name: "CourseSeatPlans");

            migrationBuilder.DropTable(
                name: "AllocationRuns");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_AdmissionApplications_ApplicationId_CourseId",
                table: "AdmissionApplications");

            migrationBuilder.DropIndex(
                name: "IX_AdmissionApplications_CategoryVerifiedByUserId",
                table: "AdmissionApplications");

            migrationBuilder.DropIndex(
                name: "IX_AdmissionApplications_CourseId_Status_MeritScore_SubmittedUtc_ApplicationId",
                table: "AdmissionApplications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AdmissionApplications_ApplicantCategory",
                table: "AdmissionApplications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AdmissionApplications_CategoryReviewerPair",
                table: "AdmissionApplications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AdmissionApplications_MeritScore",
                table: "AdmissionApplications");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AdmissionApplications_VerifiedCategoryAndScore",
                table: "AdmissionApplications");

            migrationBuilder.DropColumn(
                name: "ApplicantCategory",
                table: "AdmissionApplications");

            migrationBuilder.DropColumn(
                name: "CategoryVerified",
                table: "AdmissionApplications");

            migrationBuilder.DropColumn(
                name: "CategoryVerifiedByUserId",
                table: "AdmissionApplications");

            migrationBuilder.DropColumn(
                name: "CategoryVerifiedUtc",
                table: "AdmissionApplications");

            migrationBuilder.DropColumn(
                name: "MeritScore",
                table: "AdmissionApplications");
        }
    }
}
