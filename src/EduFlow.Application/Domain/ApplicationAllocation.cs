using EduFlow.Application.Allocation;

namespace EduFlow.Application.Domain;

public sealed class ApplicationAllocation
{
    public long ApplicationId { get; set; }
    public int CourseId { get; set; }
    public ApplicantCategory ApplicantCategory { get; set; }
    public AllocationOutcome Outcome { get; set; }
    public AllocationSeatPool? SeatPool { get; set; }
    public int OverallMeritRank { get; set; }
    public int? OpenWaitlistRank { get; set; }
    public int? CategoryWaitlistRank { get; set; }
    public long? LastRunId { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public DateTimeOffset? OfferDeadlineUtc { get; set; }
    public AllocationOfferResponse? OfferResponse { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public AdmissionApplication? Application { get; set; }
    public Course? Course { get; set; }
    public AllocationRun? LastRun { get; set; }
}