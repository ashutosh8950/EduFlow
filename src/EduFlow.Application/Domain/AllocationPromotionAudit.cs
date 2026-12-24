using EduFlow.Application.Allocation;

namespace EduFlow.Application.Domain;

public sealed class AllocationPromotionAudit
{
    public long AuditId { get; set; }
    public long RunId { get; set; }
    public int CourseId { get; set; }
    public long ReleasedApplicationId { get; set; }
    public long PromotedApplicationId { get; set; }
    public AllocationSeatPool SeatPool { get; set; }
    public int PriorWaitlistRank { get; set; }
    public string ActorUserId { get; set; } = string.Empty;
    public DateTimeOffset PromotedUtc { get; set; }

    public AllocationRun? Run { get; set; }
    public Course? Course { get; set; }
    public AdmissionApplication? ReleasedApplication { get; set; }
    public AdmissionApplication? PromotedApplication { get; set; }
}