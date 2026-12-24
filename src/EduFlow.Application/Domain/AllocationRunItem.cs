using EduFlow.Application.Allocation;

namespace EduFlow.Application.Domain;

public sealed class AllocationRunItem
{
    public long RunId { get; set; }
    public long ApplicationId { get; set; }
    public ApplicantCategory Category { get; set; }
    public decimal MeritScore { get; set; }
    public DateTimeOffset RankingTimestampUtc { get; set; }
    public int OverallMeritRank { get; set; }
    public AllocationOutcome Outcome { get; set; }
    public AllocationSeatPool? SeatPool { get; set; }
    public int? OpenWaitlistRank { get; set; }
    public int? CategoryWaitlistRank { get; set; }

    public AllocationRun? Run { get; set; }
    public AdmissionApplication? Application { get; set; }
}