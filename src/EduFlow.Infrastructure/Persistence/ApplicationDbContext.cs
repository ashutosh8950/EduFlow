using EduFlow.Application.Domain;
using EduFlow.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<StudentProfile> StudentProfiles => Set<StudentProfile>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseSeatPlan> CourseSeatPlans => Set<CourseSeatPlan>();
    public DbSet<AdmissionApplication> AdmissionApplications => Set<AdmissionApplication>();
    public DbSet<ApplicationStatusHistory> ApplicationStatusHistory => Set<ApplicationStatusHistory>();
    public DbSet<ApplicationAllocation> ApplicationAllocations => Set<ApplicationAllocation>();
    public DbSet<AllocationRun> AllocationRuns => Set<AllocationRun>();
    public DbSet<AllocationRunItem> AllocationRunItems => Set<AllocationRunItem>();
    public DbSet<AllocationPromotionAudit> AllocationPromotionAudits => Set<AllocationPromotionAudit>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.FirstName).HasMaxLength(100).IsRequired();
            entity.Property(user => user.LastName).HasMaxLength(100).IsRequired();
            entity.Property(user => user.IsActive).HasDefaultValue(true);
            entity.Property(user => user.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasIndex(user => user.NormalizedEmail)
                .IsUnique()
                .HasDatabaseName("EmailIndex")
                .HasFilter("[NormalizedEmail] IS NOT NULL");
        });

        builder.Entity<StudentProfile>(entity =>
        {
            entity.ToTable("StudentProfiles");
            entity.HasKey(profile => profile.UserId);
            entity.Property(profile => profile.UserId).HasMaxLength(450);
            entity.Property(profile => profile.AddressLine).HasMaxLength(200);
            entity.Property(profile => profile.City).HasMaxLength(100);
            entity.Property(profile => profile.Region).HasMaxLength(100);
            entity.Property(profile => profile.PostalCode).HasMaxLength(20);
            entity.Property(profile => profile.UpdatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasOne<ApplicationUser>()
                .WithOne()
                .HasForeignKey<StudentProfile>(profile => profile.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Course>(entity =>
        {
            entity.ToTable("Courses", table => table.HasCheckConstraint(
                "CK_Courses_DurationMonths",
                "[DurationMonths] IS NULL OR [DurationMonths] > 0"));
            entity.HasKey(course => course.CourseId);
            entity.Property(course => course.Code).HasMaxLength(20).IsRequired();
            entity.Property(course => course.Name).HasMaxLength(150).IsRequired();
            entity.Property(course => course.Description).HasMaxLength(2000).IsRequired();
            entity.Property(course => course.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasIndex(course => course.Code).IsUnique();
            entity.HasIndex(course => course.IsActive);
            entity.HasOne(course => course.SeatPlan)
                .WithOne(seatPlan => seatPlan.Course)
                .HasForeignKey<CourseSeatPlan>(seatPlan => seatPlan.CourseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CourseSeatPlan>(entity =>
        {
            entity.ToTable("CourseSeatPlans", table =>
            {
                table.HasCheckConstraint(
                    "CK_CourseSeatPlans_NonnegativeSeats",
                    "[TotalSeats] >= 0 AND [OpenSeats] >= 0 AND [OBCSeats] >= 0 AND [SCSeats] >= 0 AND [STSeats] >= 0 AND [EWSSeats] >= 0");
                table.HasCheckConstraint(
                    "CK_CourseSeatPlans_TotalSeatsMatchPools",
                    "[TotalSeats] = [OpenSeats] + [OBCSeats] + [SCSeats] + [STSeats] + [EWSSeats]");
            });
            entity.HasKey(seatPlan => seatPlan.CourseId);
            entity.Property(seatPlan => seatPlan.RowVersion).IsRowVersion();
        });

        builder.Entity<AdmissionApplication>(entity =>
        {
            entity.ToTable("AdmissionApplications", table =>
            {
                table.HasCheckConstraint(
                    "CK_AdmissionApplications_Status",
                    "[Status] IN ('Draft', 'Submitted', 'UnderReview', 'Approved', 'Rejected', 'Withdrawn')");
                table.HasCheckConstraint(
                    "CK_AdmissionApplications_ApplicantCategory",
                    "[ApplicantCategory] IS NULL OR [ApplicantCategory] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint(
                    "CK_AdmissionApplications_MeritScore",
                    "[MeritScore] IS NULL OR ([MeritScore] >= 0 AND [MeritScore] <= 100)");
                table.HasCheckConstraint(
                    "CK_AdmissionApplications_CategoryReviewerPair",
                    "([CategoryVerifiedByUserId] IS NULL AND [CategoryVerifiedUtc] IS NULL) OR ([CategoryVerifiedByUserId] IS NOT NULL AND [CategoryVerifiedUtc] IS NOT NULL)");
                table.HasCheckConstraint(
                    "CK_AdmissionApplications_VerifiedCategoryAndScore",
                    "[CategoryVerified] = 0 OR ([ApplicantCategory] IS NOT NULL AND [MeritScore] IS NOT NULL AND [CategoryVerifiedByUserId] IS NOT NULL AND [CategoryVerifiedUtc] IS NOT NULL)");
            });
            entity.HasKey(application => application.ApplicationId);
            entity.Property(application => application.StudentUserId).HasMaxLength(450).IsRequired();
            entity.Property(application => application.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(application => application.ApplicantCategory).HasConversion<string>().HasMaxLength(16);
            entity.Property(application => application.MeritScore).HasPrecision(5, 2);
            entity.Property(application => application.CategoryVerified).HasDefaultValue(false);
            entity.Property(application => application.CategoryVerifiedByUserId).HasMaxLength(450);
            entity.Property(application => application.PersonalStatement).HasMaxLength(4000);
            entity.Property(application => application.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(application => application.RowVersion).IsRowVersion();
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(application => application.StudentUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(application => application.Course)
                .WithMany()
                .HasForeignKey(application => application.CourseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(application => application.StatusHistory)
                .WithOne()
                .HasForeignKey(history => history.ApplicationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasAlternateKey(application => new { application.ApplicationId, application.CourseId })
                .HasName("AK_AdmissionApplications_ApplicationId_CourseId");
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(application => application.CategoryVerifiedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(application => new { application.StudentUserId, application.CreatedUtc });
            entity.HasIndex(application => new { application.Status, application.CreatedUtc });
            entity.HasIndex(application => new { application.CourseId, application.Status });
            entity.HasIndex(application => new
                {
                    application.CourseId,
                    application.Status,
                    application.MeritScore,
                    application.SubmittedUtc,
                    application.ApplicationId
                })
                .HasDatabaseName("IX_AdmissionApplications_CourseId_Status_MeritScore_SubmittedUtc_ApplicationId");
            entity.HasIndex(application => application.CategoryVerifiedByUserId);
            entity.HasIndex(application => new { application.StudentUserId, application.CourseId })
                .IsUnique()
                .HasDatabaseName("UX_AdmissionApplications_StudentUserId_CourseId");
        });

        builder.Entity<ApplicationAllocation>(entity =>
        {
            entity.ToTable("ApplicationAllocations", table =>
            {
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_ApplicantCategory",
                    "[ApplicantCategory] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_Outcome",
                    "[Outcome] IN ('Allocated', 'Waitlisted', 'Released')");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_SeatPool",
                    "[SeatPool] IS NULL OR [SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_PositiveRanks",
                    "[OverallMeritRank] > 0 AND ([OpenWaitlistRank] IS NULL OR [OpenWaitlistRank] > 0) AND ([CategoryWaitlistRank] IS NULL OR [CategoryWaitlistRank] > 0)");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_OfferState",
                    "([Outcome] = 'Allocated' AND [SeatPool] IS NOT NULL AND [OfferDeadlineUtc] IS NOT NULL AND [OfferResponse] IN ('Pending', 'Accepted')) OR ([Outcome] = 'Waitlisted' AND [SeatPool] IS NULL AND [OfferDeadlineUtc] IS NULL AND [OfferResponse] IS NULL) OR ([Outcome] = 'Released' AND [SeatPool] IS NULL)");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_WaitlistRanks",
                    "([Outcome] <> 'Waitlisted' AND [OpenWaitlistRank] IS NULL AND [CategoryWaitlistRank] IS NULL) OR ([Outcome] = 'Waitlisted' AND [OpenWaitlistRank] IS NOT NULL)");
                table.HasCheckConstraint(
                    "CK_ApplicationAllocations_OfferResponse",
                    "[OfferResponse] IS NULL OR [OfferResponse] IN ('Pending', 'Accepted', 'Declined', 'Expired')");
            });
            entity.HasKey(allocation => allocation.ApplicationId);
            entity.Property(allocation => allocation.ApplicantCategory).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(allocation => allocation.Outcome).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(allocation => allocation.SeatPool).HasConversion<string>().HasMaxLength(16);
            entity.Property(allocation => allocation.OfferResponse).HasConversion<string>().HasMaxLength(16);
            entity.Property(allocation => allocation.UpdatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(allocation => allocation.RowVersion).IsRowVersion();
            entity.HasOne(allocation => allocation.Course)
                .WithMany()
                .HasForeignKey(allocation => allocation.CourseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.LastRun)
                .WithMany()
                .HasForeignKey(allocation => allocation.LastRunId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.Application)
                .WithOne()
                .HasForeignKey<ApplicationAllocation>(allocation => new { allocation.ApplicationId, allocation.CourseId })
                .HasPrincipalKey<AdmissionApplication>(application => new { application.ApplicationId, application.CourseId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(allocation => new { allocation.CourseId, allocation.Outcome, allocation.SeatPool, allocation.OpenWaitlistRank })
                .HasDatabaseName("IX_ApplicationAllocations_CourseId_Outcome_SeatPool_OpenWaitlistRank");
            entity.HasIndex(allocation => new { allocation.CourseId, allocation.Outcome, allocation.ApplicantCategory, allocation.CategoryWaitlistRank })
                .HasDatabaseName("IX_ApplicationAllocations_CourseId_Outcome_Category_CategoryWaitlistRank");
            entity.HasIndex(allocation => new { allocation.CourseId, allocation.OpenWaitlistRank })
                .IsUnique()
                .HasFilter("[Outcome] = 'Waitlisted' AND [OpenWaitlistRank] IS NOT NULL")
                .HasDatabaseName("UX_ApplicationAllocations_CourseId_OpenWaitlistRank");
            entity.HasIndex(allocation => new { allocation.CourseId, allocation.ApplicantCategory, allocation.CategoryWaitlistRank })
                .IsUnique()
                .HasFilter("[Outcome] = 'Waitlisted' AND [CategoryWaitlistRank] IS NOT NULL")
                .HasDatabaseName("UX_ApplicationAllocations_CourseId_Category_CategoryWaitlistRank");
        });

        builder.Entity<AllocationRun>(entity =>
        {
            entity.ToTable("AllocationRuns", table =>
            {
                table.HasCheckConstraint("CK_AllocationRuns_Mode", "[Mode] IN ('Committed', 'Promotion')");
                table.HasCheckConstraint(
                    "CK_AllocationRuns_Counts",
                    "[EligibleCount] >= 0 AND [AllocatedCount] >= 0 AND [WaitlistedCount] >= 0 AND [VacantSeatCount] >= 0");
                table.HasCheckConstraint("CK_AllocationRuns_CompletedAfterStarted", "[CompletedUtc] >= [StartedUtc]");
            });
            entity.HasKey(run => run.RunId);
            entity.Property(run => run.RunId).ValueGeneratedOnAdd();
            entity.Property(run => run.TriggeredByUserId).HasMaxLength(450).IsRequired();
            entity.Property(run => run.Mode).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(run => run.SeatPlanVersion).HasColumnType("binary(8)").IsRequired();
            entity.Property(run => run.IdempotencyKey).HasMaxLength(100).IsRequired();
            entity.Property(run => run.InputFingerprint).HasMaxLength(64).IsRequired();
            entity.Property(run => run.InputSnapshotSummary).HasColumnType("nvarchar(max)").IsRequired();
            entity.Property(run => run.ResultSummary).HasColumnType("nvarchar(max)").IsRequired();
            entity.HasOne(run => run.Course).WithMany().HasForeignKey(run => run.CourseId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(run => run.TriggeredByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(run => new { run.CourseId, run.IdempotencyKey }).IsUnique()
                .HasDatabaseName("UX_AllocationRuns_CourseId_IdempotencyKey");
            entity.HasIndex(run => new { run.CourseId, run.StartedUtc })
                .HasDatabaseName("IX_AllocationRuns_CourseId_StartedUtc");
        });

        builder.Entity<AllocationRunItem>(entity =>
        {
            entity.ToTable("AllocationRunItems", table =>
            {
                table.HasCheckConstraint("CK_AllocationRunItems_Category", "[Category] IN ('General', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint("CK_AllocationRunItems_MeritScore", "[MeritScore] >= 0 AND [MeritScore] <= 100");
                table.HasCheckConstraint("CK_AllocationRunItems_Outcome", "[Outcome] IN ('Allocated', 'Waitlisted', 'Released')");
                table.HasCheckConstraint("CK_AllocationRunItems_SeatPool", "[SeatPool] IS NULL OR [SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint(
                    "CK_AllocationRunItems_PositiveRanks",
                    "[OverallMeritRank] > 0 AND ([OpenWaitlistRank] IS NULL OR [OpenWaitlistRank] > 0) AND ([CategoryWaitlistRank] IS NULL OR [CategoryWaitlistRank] > 0)");
            });
            entity.HasKey(item => new { item.RunId, item.ApplicationId });
            entity.Property(item => item.Category).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(item => item.MeritScore).HasPrecision(5, 2);
            entity.Property(item => item.Outcome).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(item => item.SeatPool).HasConversion<string>().HasMaxLength(16);
            entity.HasOne(item => item.Run).WithMany(run => run.Items).HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Application).WithMany().HasForeignKey(item => item.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(item => new { item.ApplicationId, item.RunId })
                .HasDatabaseName("IX_AllocationRunItems_ApplicationId_RunId");
        });

        builder.Entity<AllocationPromotionAudit>(entity =>
        {
            entity.ToTable("AllocationPromotionAudit", table =>
            {
                table.HasCheckConstraint("CK_AllocationPromotionAudit_SeatPool", "[SeatPool] IN ('Open', 'OBC', 'SC', 'ST', 'EWS')");
                table.HasCheckConstraint("CK_AllocationPromotionAudit_PriorWaitlistRank", "[PriorWaitlistRank] > 0");
            });
            entity.HasKey(audit => audit.AuditId);
            entity.Property(audit => audit.AuditId).ValueGeneratedOnAdd();
            entity.Property(audit => audit.SeatPool).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(audit => audit.ActorUserId).HasMaxLength(450).IsRequired();
            entity.HasOne(audit => audit.Run).WithMany(run => run.Promotions).HasForeignKey(audit => audit.RunId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(audit => audit.Course).WithMany().HasForeignKey(audit => audit.CourseId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(audit => audit.ReleasedApplication).WithMany().HasForeignKey(audit => audit.ReleasedApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(audit => audit.PromotedApplication).WithMany().HasForeignKey(audit => audit.PromotedApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(audit => audit.ActorUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(audit => new { audit.RunId, audit.PromotedApplicationId }).IsUnique()
                .HasDatabaseName("UX_AllocationPromotionAudit_RunId_PromotedApplicationId");
            entity.HasIndex(audit => new { audit.CourseId, audit.PromotedUtc })
                .HasDatabaseName("IX_AllocationPromotionAudit_CourseId_PromotedUtc");
        });

        builder.Entity<ApplicationStatusHistory>(entity =>
        {
            entity.ToTable("ApplicationStatusHistory", table =>
            {
                table.HasCheckConstraint(
                    "CK_ApplicationStatusHistory_FromStatus",
                    "[FromStatus] IS NULL OR [FromStatus] IN ('Draft', 'Submitted', 'UnderReview', 'Approved', 'Rejected', 'Withdrawn')");
                table.HasCheckConstraint(
                    "CK_ApplicationStatusHistory_ToStatus",
                    "[ToStatus] IN ('Draft', 'Submitted', 'UnderReview', 'Approved', 'Rejected', 'Withdrawn')");
            });
            entity.HasKey(history => history.HistoryId);
            entity.Property(history => history.ChangedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(history => history.FromStatus).HasConversion<string>().HasMaxLength(24);
            entity.Property(history => history.ToStatus).HasConversion<string>().HasMaxLength(24).IsRequired();
            entity.Property(history => history.PublicMessage).HasMaxLength(500);
            entity.Property(history => history.InternalNote).HasMaxLength(2000);
            entity.Property(history => history.ChangedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(history => history.ChangedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(history => new { history.ApplicationId, history.ChangedAtUtc });
        });

        builder.Entity<IdentityRole>().HasData(
            new IdentityRole
            {
                Id = "00000000-0000-0000-0000-000000000001",
                Name = RoleNames.Student,
                NormalizedName = "STUDENT",
                ConcurrencyStamp = "00000000-0000-0000-0000-000000000001"
            },
            new IdentityRole
            {
                Id = "00000000-0000-0000-0000-000000000002",
                Name = RoleNames.AdmissionsOfficer,
                NormalizedName = "ADMISSIONSOFFICER",
                ConcurrencyStamp = "00000000-0000-0000-0000-000000000002"
            },
            new IdentityRole
            {
                Id = "00000000-0000-0000-0000-000000000003",
                Name = RoleNames.Administrator,
                NormalizedName = "ADMINISTRATOR",
                ConcurrencyStamp = "00000000-0000-0000-0000-000000000003"
            });
    }
}
