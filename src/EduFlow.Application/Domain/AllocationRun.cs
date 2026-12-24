using EduFlow.Application.Allocation;

namespace EduFlow.Application.Domain;

public sealed class AllocationRun
{
    public long RunId { get; set; }
    public int CourseId { get; set; }
    public string TriggeredByUserId { get; set; } = string.Empty;
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset CompletedUtc { get; set; }
    public AllocationRunMode Mode { get; set; }
    public byte[] SeatPlanVersion { get; set; } = [];
    public string IdempotencyKey { get; set; } = string.Empty;
    public string InputFingerprint { get; set; } = string.Empty;
    public string InputSnapshotSummary { get; set; } = string.Empty;
    public string ResultSummary { get; set; } = string.Empty;
    public int EligibleCount { get; set; }
    public int AllocatedCount { get; set; }
    public int WaitlistedCount { get; set; }
    public int VacantSeatCount { get; set; }

    public Course? Course { get; set; }
    public ICollection<AllocationRunItem> Items { get; set; } = new List<AllocationRunItem>();
    public ICollection<AllocationPromotionAudit> Promotions { get; set; } = new List<AllocationPromotionAudit>();
}