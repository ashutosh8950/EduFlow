using System.Collections.Immutable;
using EduFlow.Application.Domain;

namespace EduFlow.Application.Allocation;

public enum ApplicantCategory
{
    General,
    OBC,
    SC,
    ST,
    EWS
}

public enum AllocationSeatPool
{
    Open,
    OBC,
    SC,
    ST,
    EWS
}

public enum AllocationOutcome
{
    Allocated,
    Waitlisted,
    Released
}

public sealed record SeatAllocationSeatPlan(
    int TotalSeats,
    int OpenSeats,
    int OBCSeats,
    int SCSeats,
    int STSeats,
    int EWSSeats);

public sealed record SeatAllocationCandidate(
    long ApplicationId,
    AdmissionStatus Status,
    ApplicantCategory? Category,
    bool CategoryVerified,
    decimal? MeritScore,
    DateTimeOffset? SubmittedUtc,
    DateTimeOffset CreatedUtc);

public sealed record SeatAllocationInput(
    SeatAllocationSeatPlan SeatPlan,
    ImmutableArray<SeatAllocationCandidate> Candidates);

public sealed record SeatAllocationApplicantResult(
    long ApplicationId,
    ApplicantCategory Category,
    decimal MeritScore,
    DateTimeOffset RankingTimestampUtc,
    int MeritRank,
    AllocationOutcome Outcome,
    AllocationSeatPool? SeatPool,
    int? OpenWaitlistRank,
    int? CategoryWaitlistRank);

public sealed record SeatAllocationResult(
    SeatAllocationSeatPlan SeatPlan,
    ImmutableArray<SeatAllocationApplicantResult> Applicants);

public sealed record ReleasedSeat(AllocationSeatPool Pool, long? ReleasedApplicationId);

public sealed record SeatAllocationPromotionResult(
    SeatAllocationResult Allocation,
    long? PromotedApplicationId);

public sealed class SeatAllocationEngine
{
    private static readonly ApplicantCategory[] ReservedCategories =
    [
        ApplicantCategory.OBC,
        ApplicantCategory.SC,
        ApplicantCategory.ST,
        ApplicantCategory.EWS
    ];

    public SeatAllocationResult Allocate(SeatAllocationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateSeatPlan(input.SeatPlan);
        if (input.Candidates.IsDefault)
        {
            throw new ArgumentException("Candidates must be an initialized immutable array.", nameof(input));
        }

        var applicationIds = new HashSet<long>();
        var eligible = new List<RankedCandidate>();
        foreach (var candidate in input.Candidates)
        {
            ValidateCandidate(candidate, applicationIds);
            if (candidate.Status != AdmissionStatus.Approved ||
                !candidate.CategoryVerified ||
                candidate.Category is null ||
                candidate.MeritScore is null)
            {
                continue;
            }

            eligible.Add(new RankedCandidate(
                candidate.ApplicationId,
                candidate.Category.Value,
                candidate.MeritScore.Value,
                candidate.SubmittedUtc ?? candidate.CreatedUtc));
        }

        var ranked = eligible
            .OrderByDescending(candidate => candidate.MeritScore)
            .ThenBy(candidate => candidate.RankingTimestampUtc)
            .ThenBy(candidate => candidate.ApplicationId)
            .Select((candidate, index) => candidate with { MeritRank = index + 1 })
            .ToArray();

        var assignments = new Dictionary<long, AllocationSeatPool>();
        foreach (var candidate in ranked.Take(input.SeatPlan.OpenSeats))
        {
            assignments.Add(candidate.ApplicationId, AllocationSeatPool.Open);
        }

        foreach (var category in ReservedCategories)
        {
            var pool = ToSeatPool(category);
            foreach (var candidate in ranked
                         .Where(candidate => candidate.Category == category && !assignments.ContainsKey(candidate.ApplicationId))
                         .Take(GetPoolCapacity(input.SeatPlan, pool)))
            {
                assignments.Add(candidate.ApplicationId, pool);
            }
        }

        var openWaitlistRanks = new Dictionary<long, int>();
        var categoryWaitlistRanks = new Dictionary<long, int>();
        var waiting = ranked.Where(candidate => !assignments.ContainsKey(candidate.ApplicationId)).ToArray();
        for (var index = 0; index < waiting.Length; index++)
        {
            var candidate = waiting[index];
            openWaitlistRanks.Add(candidate.ApplicationId, index + 1);
        }

        foreach (var category in ReservedCategories)
        {
            var categoryWaitlist = waiting.Where(candidate => candidate.Category == category).ToArray();
            for (var index = 0; index < categoryWaitlist.Length; index++)
            {
                categoryWaitlistRanks.Add(categoryWaitlist[index].ApplicationId, index + 1);
            }
        }

        var results = ranked.Select(candidate => assignments.TryGetValue(candidate.ApplicationId, out var pool)
                ? new SeatAllocationApplicantResult(
                    candidate.ApplicationId,
                    candidate.Category,
                    candidate.MeritScore,
                    candidate.RankingTimestampUtc,
                    candidate.MeritRank,
                    AllocationOutcome.Allocated,
                    pool,
                    null,
                    null)
                : new SeatAllocationApplicantResult(
                    candidate.ApplicationId,
                    candidate.Category,
                    candidate.MeritScore,
                    candidate.RankingTimestampUtc,
                    candidate.MeritRank,
                    AllocationOutcome.Waitlisted,
                    null,
                     openWaitlistRanks[candidate.ApplicationId],
                     candidate.Category == ApplicantCategory.General
                         ? null
                         : categoryWaitlistRanks.GetValueOrDefault(candidate.ApplicationId)))
            .ToImmutableArray();

        return new SeatAllocationResult(input.SeatPlan, results);
    }

    public SeatAllocationPromotionResult Promote(SeatAllocationResult currentResult, ReleasedSeat releasedSeat)
    {
        ArgumentNullException.ThrowIfNull(currentResult);
        ArgumentNullException.ThrowIfNull(releasedSeat);
        ValidateSeatPlan(currentResult.SeatPlan);
        if (!Enum.IsDefined(releasedSeat.Pool))
        {
            throw new ArgumentOutOfRangeException(nameof(releasedSeat), "Released seat pool is invalid.");
        }
        if (currentResult.Applicants.IsDefault)
        {
            throw new ArgumentException("Allocation results must be an initialized immutable array.", nameof(currentResult));
        }
        if (GetPoolCapacity(currentResult.SeatPlan, releasedSeat.Pool) == 0)
        {
            throw new ArgumentException("A seat cannot be released from a pool with zero capacity.", nameof(releasedSeat));
        }

        var releaseIndex = -1;
        if (releasedSeat.ReleasedApplicationId is long releasedApplicationId)
        {
            releaseIndex = FindApplicationIndex(currentResult.Applicants, releasedApplicationId);
            if (releaseIndex < 0)
            {
                throw new ArgumentException("Released application is not present in the current allocation.", nameof(releasedSeat));
            }

            var releasedApplicant = currentResult.Applicants[releaseIndex];
            if (releasedApplicant.Outcome != AllocationOutcome.Allocated || releasedApplicant.SeatPool != releasedSeat.Pool)
            {
                throw new ArgumentException("Released application is not allocated to the released seat pool.", nameof(releasedSeat));
            }
        }

        var promoted = currentResult.Applicants
            .Where(applicant => applicant.Outcome == AllocationOutcome.Waitlisted && IsEligibleForPool(applicant, releasedSeat.Pool))
            .OrderBy(applicant => GetPoolWaitlistRank(applicant, releasedSeat.Pool))
            .ThenBy(applicant => applicant.MeritRank)
            .FirstOrDefault();

        var promotedIndex = promoted is null
            ? -1
            : FindApplicationIndex(currentResult.Applicants, promoted.ApplicationId);

        var updated = currentResult.Applicants.ToBuilder();
        if (releaseIndex >= 0)
        {
            updated[releaseIndex] = updated[releaseIndex] with
            {
                Outcome = AllocationOutcome.Released,
                SeatPool = null,
                OpenWaitlistRank = null,
                CategoryWaitlistRank = null
            };
        }
        if (promotedIndex >= 0)
        {
            updated[promotedIndex] = updated[promotedIndex] with
            {
                Outcome = AllocationOutcome.Allocated,
                SeatPool = releasedSeat.Pool,
                OpenWaitlistRank = null,
                CategoryWaitlistRank = null
            };
        }

        RecomputeWaitlistRanks(updated);
        var result = new SeatAllocationResult(currentResult.SeatPlan, updated.ToImmutable());
        return new SeatAllocationPromotionResult(result, promoted?.ApplicationId);
    }

    private static void ValidateSeatPlan(SeatAllocationSeatPlan? seatPlan)
    {
        ArgumentNullException.ThrowIfNull(seatPlan);
        if (seatPlan.TotalSeats < 0 || seatPlan.OpenSeats < 0 || seatPlan.OBCSeats < 0 ||
            seatPlan.SCSeats < 0 || seatPlan.STSeats < 0 || seatPlan.EWSSeats < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seatPlan), "Seat counts cannot be negative.");
        }

        var configuredSeats = (long)seatPlan.OpenSeats + seatPlan.OBCSeats + seatPlan.SCSeats +
                              seatPlan.STSeats + seatPlan.EWSSeats;
        if (configuredSeats != seatPlan.TotalSeats)
        {
            throw new ArgumentException("Open and reserved seat quotas must sum to total seats.", nameof(seatPlan));
        }
    }

    private static void ValidateCandidate(SeatAllocationCandidate candidate, HashSet<long> applicationIds)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.ApplicationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(candidate), "Application IDs must be positive.");
        }
        if (!applicationIds.Add(candidate.ApplicationId))
        {
            throw new ArgumentException($"Duplicate application ID {candidate.ApplicationId}.", nameof(candidate));
        }
        if (!Enum.IsDefined(candidate.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(candidate), "Application status is invalid.");
        }
        if (candidate.Category is ApplicantCategory category && !Enum.IsDefined(category))
        {
            throw new ArgumentOutOfRangeException(nameof(candidate), "Applicant category is invalid.");
        }
        if (candidate.MeritScore is decimal score && (score < 0m || score > 100m))
        {
            throw new ArgumentOutOfRangeException(nameof(candidate), "Merit score must be between 0 and 100.");
        }
        if (candidate.CreatedUtc == default ||
            (candidate.SubmittedUtc.HasValue && candidate.SubmittedUtc.Value == default))
        {
            throw new ArgumentException("Creation and supplied submission timestamps must be valid.", nameof(candidate));
        }
    }

    private static int GetPoolCapacity(SeatAllocationSeatPlan seatPlan, AllocationSeatPool pool) => pool switch
    {
        AllocationSeatPool.Open => seatPlan.OpenSeats,
        AllocationSeatPool.OBC => seatPlan.OBCSeats,
        AllocationSeatPool.SC => seatPlan.SCSeats,
        AllocationSeatPool.ST => seatPlan.STSeats,
        AllocationSeatPool.EWS => seatPlan.EWSSeats,
        _ => throw new ArgumentOutOfRangeException(nameof(pool), "Seat pool is invalid.")
    };

    private static AllocationSeatPool ToSeatPool(ApplicantCategory category) => category switch
    {
        ApplicantCategory.OBC => AllocationSeatPool.OBC,
        ApplicantCategory.SC => AllocationSeatPool.SC,
        ApplicantCategory.ST => AllocationSeatPool.ST,
        ApplicantCategory.EWS => AllocationSeatPool.EWS,
        _ => throw new ArgumentOutOfRangeException(nameof(category), "General applicants do not have a reserved seat pool.")
    };

    private static bool IsEligibleForPool(SeatAllocationApplicantResult applicant, AllocationSeatPool pool) => pool switch
    {
        AllocationSeatPool.Open => applicant.OpenWaitlistRank is not null,
        AllocationSeatPool.OBC => applicant.Category == ApplicantCategory.OBC && applicant.CategoryWaitlistRank is not null,
        AllocationSeatPool.SC => applicant.Category == ApplicantCategory.SC && applicant.CategoryWaitlistRank is not null,
        AllocationSeatPool.ST => applicant.Category == ApplicantCategory.ST && applicant.CategoryWaitlistRank is not null,
        AllocationSeatPool.EWS => applicant.Category == ApplicantCategory.EWS && applicant.CategoryWaitlistRank is not null,
        _ => false
    };

    private static int GetPoolWaitlistRank(SeatAllocationApplicantResult applicant, AllocationSeatPool pool) =>
        pool == AllocationSeatPool.Open
            ? applicant.OpenWaitlistRank!.Value
            : applicant.CategoryWaitlistRank!.Value;

    private static int FindApplicationIndex(ImmutableArray<SeatAllocationApplicantResult> applicants, long applicationId)
    {
        for (var index = 0; index < applicants.Length; index++)
        {
            if (applicants[index].ApplicationId == applicationId)
            {
                return index;
            }
        }

        return -1;
    }

    private static void RecomputeWaitlistRanks(ImmutableArray<SeatAllocationApplicantResult>.Builder applicants)
    {
        var waiting = applicants
            .Select((applicant, index) => (applicant, index))
            .Where(item => item.applicant.Outcome == AllocationOutcome.Waitlisted)
            .OrderBy(item => item.applicant.MeritRank)
            .ThenBy(item => item.applicant.ApplicationId)
            .ToArray();

        var categoryRanks = new Dictionary<ApplicantCategory, int>();
        for (var index = 0; index < waiting.Length; index++)
        {
            var (applicant, resultIndex) = waiting[index];
            int? categoryRank = null;
            if (applicant.Category != ApplicantCategory.General)
            {
                var nextRank = categoryRanks.GetValueOrDefault(applicant.Category) + 1;
                categoryRanks[applicant.Category] = nextRank;
                categoryRank = nextRank;
            }

            applicants[resultIndex] = applicant with
            {
                OpenWaitlistRank = index + 1,
                CategoryWaitlistRank = categoryRank
            };
        }
    }

    private sealed record RankedCandidate(
        long ApplicationId,
        ApplicantCategory Category,
        decimal MeritScore,
        DateTimeOffset RankingTimestampUtc,
        int MeritRank = 0);
}
