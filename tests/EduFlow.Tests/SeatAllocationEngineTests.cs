using System.Collections.Immutable;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;

namespace EduFlow.Tests;

public sealed class SeatAllocationEngineTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly SeatAllocationEngine engine = new();

    [Fact]
    public void RejectsNegativeTotalSeatCount()
    {
        var input = new SeatAllocationInput(new SeatAllocationSeatPlan(-1, 0, 0, 0, 0, 0), []);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsNegativeOpenSeatCount()
    {
        var input = new SeatAllocationInput(new SeatAllocationSeatPlan(0, -1, 0, 0, 0, 0), []);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsNegativeReservedSeatCount()
    {
        var input = new SeatAllocationInput(new SeatAllocationSeatPlan(0, 0, 0, -1, 0, 0), []);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsSeatPlanWhenPoolSumDoesNotMatchTotal()
    {
        var input = new SeatAllocationInput(new SeatAllocationSeatPlan(3, 1, 1, 0, 0, 0), []);

        var exception = Assert.Throws<ArgumentException>(() => engine.Allocate(input));

        Assert.Contains("must sum to total seats", exception.Message);
    }

    [Fact]
    public void RejectsDuplicateApplicationIds()
    {
        var input = CreateInput(1, candidates: [Candidate(1), Candidate(1, score: 90m)]);

        Assert.Throws<ArgumentException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsNonPositiveApplicationIds()
    {
        var input = CreateInput(1, candidates: [Candidate(0)]);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsMeritScoreBelowZero()
    {
        var input = CreateInput(1, candidates: [Candidate(1, score: -0.01m)]);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsMeritScoreAboveOneHundred()
    {
        var input = CreateInput(1, candidates: [Candidate(1, score: 100.01m)]);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void RejectsUndefinedApplicantCategory()
    {
        var input = CreateInput(1, candidates: [Candidate(1, category: (ApplicantCategory)999)]);

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.Allocate(input));
    }

    [Fact]
    public void AcceptsZeroAndOneHundredScoreBoundaries()
    {
        var result = engine.Allocate(CreateInput(2,
            candidates: [Candidate(1, score: 0m), Candidate(2, score: 100m)]));

        Assert.Equal(100m, Applicant(result, 2).MeritScore);
        Assert.Equal(0m, Applicant(result, 1).MeritScore);
    }

    [Fact]
    public void RanksHigherMeritScoreFirst()
    {
        var result = engine.Allocate(CreateInput(2,
            candidates: [Candidate(1, score: 50m), Candidate(2, score: 99m)]));

        Assert.Equal(1, Applicant(result, 2).MeritRank);
        Assert.Equal(2, Applicant(result, 1).MeritRank);
    }

    [Fact]
    public void BreaksEqualScoresByEarlierSubmission()
    {
        var result = engine.Allocate(CreateInput(1, candidates:
        [
            Candidate(1, score: 80m, submittedMinute: 20),
            Candidate(2, score: 80m, submittedMinute: 10)
        ]));

        Assert.Equal(AllocationOutcome.Allocated, Applicant(result, 2).Outcome);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 1).Outcome);
    }

    [Fact]
    public void BreaksEqualScoresAndSubmissionByApplicationId()
    {
        var result = engine.Allocate(CreateInput(1, candidates:
        [
            Candidate(2, score: 80m, submittedMinute: 10),
            Candidate(1, score: 80m, submittedMinute: 10)
        ]));

        Assert.Equal(AllocationOutcome.Allocated, Applicant(result, 1).Outcome);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 2).Outcome);
    }

    [Fact]
    public void InputOrderDoesNotChangeAllocationResult()
    {
        var firstInput = CreateInput(2, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 90m, 5),
            Candidate(2, ApplicantCategory.General, 85m, 1),
            Candidate(3, ApplicantCategory.SC, 80m, 2),
            Candidate(4, ApplicantCategory.OBC, 75m, 3)
        ]);
        var secondInput = firstInput with { Candidates = firstInput.Candidates.Reverse().ToImmutableArray() };

        AssertEquivalentResults(engine.Allocate(firstInput), engine.Allocate(secondInput));
    }

    [Fact]
    public void AllocatesOpenSeatsAcrossAllCategoriesByMerit()
    {
        var result = engine.Allocate(CreateInput(2, candidates:
        [
            Candidate(1, ApplicantCategory.General, 70m),
            Candidate(2, ApplicantCategory.OBC, 95m),
            Candidate(3, ApplicantCategory.ST, 80m)
        ]));

        Assert.Equal(AllocationSeatPool.Open, Applicant(result, 2).SeatPool);
        Assert.Equal(AllocationSeatPool.Open, Applicant(result, 3).SeatPool);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 1).Outcome);
    }

    [Fact]
    public void GeneralApplicantCanWinOnlyAnOpenSeat()
    {
        var result = engine.Allocate(CreateInput(0, obc: 1,
            candidates: [Candidate(1, ApplicantCategory.General, 100m)]));

        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 1).Outcome);
        Assert.Null(Applicant(result, 1).SeatPool);
        Assert.Equal(1, Applicant(result, 1).OpenWaitlistRank);
    }

    [Fact]
    public void ReservedApplicantWinningOpenSeatDoesNotConsumeReservedQuota()
    {
        var result = engine.Allocate(CreateInput(1, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 100m),
            Candidate(2, ApplicantCategory.OBC, 90m),
            Candidate(3, ApplicantCategory.General, 80m)
        ]));

        Assert.Equal(AllocationSeatPool.Open, Applicant(result, 1).SeatPool);
        Assert.Equal(AllocationSeatPool.OBC, Applicant(result, 2).SeatPool);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 3).Outcome);
    }

    [Fact]
    public void FillsReservedPoolFromRemainingMatchingCategory()
    {
        var result = engine.Allocate(CreateInput(0, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 90m),
            Candidate(2, ApplicantCategory.SC, 100m)
        ]));

        Assert.Equal(AllocationSeatPool.OBC, Applicant(result, 1).SeatPool);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 2).Outcome);
    }

    [Fact]
    public void DoesNotAllocateOneApplicantTwice()
    {
        var result = engine.Allocate(CreateInput(1, obc: 1,
            candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));

        Assert.Single(result.Applicants);
        Assert.Equal(AllocationSeatPool.Open, result.Applicants[0].SeatPool);
    }

    [Fact]
    public void SkipsZeroOpenSeatPool()
    {
        var result = engine.Allocate(CreateInput(0, obc: 1,
            candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));

        Assert.Equal(AllocationSeatPool.OBC, Applicant(result, 1).SeatPool);
    }

    [Fact]
    public void SkipsZeroCategoryQuota()
    {
        var result = engine.Allocate(CreateInput(1, obc: 0,
            candidates: [Candidate(1, ApplicantCategory.OBC, 90m), Candidate(2, ApplicantCategory.OBC, 80m)]));

        Assert.Equal(AllocationSeatPool.Open, Applicant(result, 1).SeatPool);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 2).Outcome);
    }

    [Fact]
    public void LeavesQuotaUnusedWhenCategoryHasNoApplicants()
    {
        var result = engine.Allocate(CreateInput(0, st: 2,
            candidates: [Candidate(1, ApplicantCategory.General, 95m)]));

        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(result, 1).Outcome);
        Assert.Equal(0, result.Applicants.Count(applicant => applicant.SeatPool == AllocationSeatPool.ST));
    }

    [Fact]
    public void AllocatesAllEligibleWhenSeatsExceedApplicants()
    {
        var result = engine.Allocate(CreateInput(2, obc: 2,
            candidates: [Candidate(1), Candidate(2, ApplicantCategory.OBC, 80m)]));

        Assert.All(result.Applicants, applicant => Assert.Equal(AllocationOutcome.Allocated, applicant.Outcome));
    }

    [Fact]
    public void ReturnsNoWaitlistWhenEveryEligibleApplicantIsAllocated()
    {
        var result = engine.Allocate(CreateInput(2, candidates: [Candidate(1), Candidate(2, score: 80m)]));

        Assert.DoesNotContain(result.Applicants, applicant => applicant.Outcome == AllocationOutcome.Waitlisted);
    }

    [Fact]
    public void BuildsOpenWaitlistRankAcrossCategories()
    {
        var result = engine.Allocate(CreateInput(1, candidates:
        [
            Candidate(1, ApplicantCategory.General, 100m),
            Candidate(2, ApplicantCategory.OBC, 90m),
            Candidate(3, ApplicantCategory.SC, 80m)
        ]));

        Assert.Equal(1, Applicant(result, 2).OpenWaitlistRank);
        Assert.Equal(2, Applicant(result, 3).OpenWaitlistRank);
    }

    [Fact]
    public void BuildsReservedWaitlistRankWithinCategory()
    {
        var result = engine.Allocate(CreateInput(0, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 100m),
            Candidate(2, ApplicantCategory.OBC, 90m),
            Candidate(3, ApplicantCategory.SC, 80m)
        ]));

        Assert.Equal(1, Applicant(result, 2).CategoryWaitlistRank);
        // Reserved-category applicants keep a category rank even when that category has zero seats this cycle.
        Assert.Equal(1, Applicant(result, 3).CategoryWaitlistRank);
    }

    [Fact]
    public void LeavesUnfilledReservedSeatsUnconvertedToOpen()
    {
        var result = engine.Allocate(CreateInput(0, obc: 2, sc: 1,
            candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));

        Assert.Equal(AllocationSeatPool.OBC, Applicant(result, 1).SeatPool);
        Assert.DoesNotContain(result.Applicants, applicant => applicant.SeatPool == AllocationSeatPool.Open);
    }

    [Fact]
    public void ExcludesNonApprovedApplications()
    {
        var result = engine.Allocate(CreateInput(2, candidates:
        [
            Candidate(1, status: AdmissionStatus.Submitted),
            Candidate(2, status: AdmissionStatus.UnderReview),
            Candidate(3, status: AdmissionStatus.Rejected)
        ]));

        Assert.Empty(result.Applicants);
    }

    [Fact]
    public void ExcludesApplicationsWithoutVerifiedCategoryOrScore()
    {
        var result = engine.Allocate(CreateInput(3, candidates:
        [
            Candidate(1, verified: false),
            Candidate(2, category: null),
            Candidate(3, score: null)
        ]));

        Assert.Empty(result.Applicants);
    }

    [Fact]
    public void UsesCreatedUtcWhenSubmissionTimestampIsMissing()
    {
        var result = engine.Allocate(CreateInput(1, candidates:
        [
            Candidate(1, score: 80m, submittedMinute: null, createdMinute: 20),
            Candidate(2, score: 80m, submittedMinute: null, createdMinute: 10)
        ]));

        Assert.Equal(AllocationOutcome.Allocated, Applicant(result, 2).Outcome);
    }

    [Fact]
    public void RejectsDefaultSuppliedSubmissionTimestamp()
    {
        var invalidCandidate = Candidate(1) with { SubmittedUtc = default(DateTimeOffset) };

        Assert.Throws<ArgumentException>(() => engine.Allocate(CreateInput(1, candidates: [invalidCandidate])));
    }

    [Fact]
    public void RejectsDefaultCreationTimestamp()
    {
        var invalidCandidate = Candidate(1) with { CreatedUtc = default };

        Assert.Throws<ArgumentException>(() => engine.Allocate(CreateInput(1, candidates: [invalidCandidate])));
    }

    [Fact]
    public void ReturnsIdenticalOutputForIdenticalInput()
    {
        var input = CreateInput(1, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 85m, 10),
            Candidate(2, ApplicantCategory.General, 85m, 10),
            Candidate(3, ApplicantCategory.ST, 70m, 5)
        ]);

        var firstResult = engine.Allocate(input);
        var secondResult = engine.Allocate(input);

        Assert.Equal(firstResult.SeatPlan, secondResult.SeatPlan);
        Assert.Equal(firstResult.Applicants.ToArray(), secondResult.Applicants.ToArray());
    }

    [Fact]
    public void EmptyCandidateSetReturnsNoAllocations()
    {
        var result = engine.Allocate(CreateInput(3, obc: 2, candidates: []));

        Assert.Empty(result.Applicants);
    }

    [Fact]
    public void ZeroCapacityPlanWaitlistsAllEligibleApplicants()
    {
        var result = engine.Allocate(CreateInput(0, candidates: [Candidate(1), Candidate(2, score: 80m)]));

        Assert.All(result.Applicants, applicant => Assert.Equal(AllocationOutcome.Waitlisted, applicant.Outcome));
        Assert.Equal([1, 2], result.Applicants.Select(applicant => applicant.OpenWaitlistRank).ToArray());
    }

    [Fact]
    public void OpenVacancyPromotesHighestOpenWaitlistApplicantAcrossCategories()
    {
        var current = engine.Allocate(CreateInput(1, candidates:
        [
            Candidate(1, ApplicantCategory.General, 100m),
            Candidate(2, ApplicantCategory.OBC, 90m),
            Candidate(3, ApplicantCategory.SC, 80m)
        ]));

        var promotion = engine.Promote(current, new ReleasedSeat(AllocationSeatPool.Open, 1));

        Assert.Equal(2, promotion.PromotedApplicationId);
        Assert.Equal(AllocationOutcome.Released, Applicant(promotion.Allocation, 1).Outcome);
        Assert.Equal(AllocationSeatPool.Open, Applicant(promotion.Allocation, 2).SeatPool);
        Assert.Equal(1, Applicant(promotion.Allocation, 3).OpenWaitlistRank);
    }

    [Fact]
    public void ReservedVacancyPromotesOnlyMatchingCategoryApplicant()
    {
        var current = engine.Allocate(CreateInput(0, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 90m),
            Candidate(2, ApplicantCategory.SC, 100m),
            Candidate(3, ApplicantCategory.OBC, 80m)
        ]));

        var promotion = engine.Promote(current, new ReleasedSeat(AllocationSeatPool.OBC, 1));

        Assert.Equal(3, promotion.PromotedApplicationId);
        Assert.Equal(AllocationSeatPool.OBC, Applicant(promotion.Allocation, 3).SeatPool);
        Assert.Equal(AllocationOutcome.Waitlisted, Applicant(promotion.Allocation, 2).Outcome);
    }

    [Fact]
    public void PromotedApplicantIsRemovedFromOtherWaitlistsAndRanksRecompute()
    {
        var current = engine.Allocate(CreateInput(1, obc: 1, candidates:
        [
            Candidate(1, ApplicantCategory.OBC, 100m),
            Candidate(2, ApplicantCategory.OBC, 90m),
            Candidate(3, ApplicantCategory.OBC, 80m),
            Candidate(4, ApplicantCategory.General, 70m)
        ]));

        var promotion = engine.Promote(current, new ReleasedSeat(AllocationSeatPool.Open, 1));

        // Applicant 2 already holds the reserved OBC seat; the next Open-waitlisted applicant is 3.
        Assert.Equal(3, promotion.PromotedApplicationId);
        Assert.Equal(AllocationOutcome.Allocated, Applicant(promotion.Allocation, 3).Outcome);
        Assert.Null(Applicant(promotion.Allocation, 3).OpenWaitlistRank);
        Assert.Null(Applicant(promotion.Allocation, 3).CategoryWaitlistRank);
        Assert.Equal(1, Applicant(promotion.Allocation, 4).OpenWaitlistRank);
        Assert.Null(Applicant(promotion.Allocation, 4).CategoryWaitlistRank);
    }

    [Fact]
    public void ReleasedSeatRemainsVacantWhenNoWaitlistedApplicantQualifies()
    {
        var current = engine.Allocate(CreateInput(1, candidates: [Candidate(1, score: 90m)]));

        var promotion = engine.Promote(current, new ReleasedSeat(AllocationSeatPool.Open, 1));

        Assert.Null(promotion.PromotedApplicationId);
        Assert.Equal(AllocationOutcome.Released, Applicant(promotion.Allocation, 1).Outcome);
    }

    [Fact]
    public void ReservedVacancyDoesNotFallBackToAnotherCategory()
    {
        var current = engine.Allocate(CreateInput(0, obc: 1, candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));
        var noWaitlist = engine.Allocate(CreateInput(0, obc: 1, candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));
        var promotion = engine.Promote(noWaitlist, new ReleasedSeat(AllocationSeatPool.OBC, 1));

        Assert.Null(promotion.PromotedApplicationId);
        Assert.Equal(AllocationOutcome.Released, Applicant(promotion.Allocation, 1).Outcome);
        Assert.Equal(AllocationOutcome.Allocated, Applicant(current, 1).Outcome);
    }

    [Fact]
    public void RejectsReleaseForApplicationAllocatedToDifferentPool()
    {
        var current = engine.Allocate(CreateInput(1, obc: 1,
            candidates: [Candidate(1, ApplicantCategory.OBC, 90m)]));

        Assert.Throws<ArgumentException>(() => engine.Promote(
            current,
            new ReleasedSeat(AllocationSeatPool.OBC, 1)));
    }

    [Fact]
    public void RejectsPromotionIntoZeroCapacityPool()
    {
        var current = engine.Allocate(CreateInput(1, candidates: [Candidate(1)]));

        Assert.Throws<ArgumentException>(() => engine.Promote(
            current,
            new ReleasedSeat(AllocationSeatPool.EWS, null)));
    }

    private static SeatAllocationInput CreateInput(
        int open,
        int obc = 0,
        int sc = 0,
        int st = 0,
        int ews = 0,
        ImmutableArray<SeatAllocationCandidate> candidates = default)
    {
        var seatPlan = new SeatAllocationSeatPlan(open + obc + sc + st + ews, open, obc, sc, st, ews);
        return new SeatAllocationInput(seatPlan, candidates.IsDefault ? [] : candidates);
    }

    private static SeatAllocationCandidate Candidate(
        long applicationId,
        ApplicantCategory? category = ApplicantCategory.General,
        decimal? score = 50m,
        int? submittedMinute = null,
        AdmissionStatus status = AdmissionStatus.Approved,
        bool verified = true,
        int? createdMinute = null) =>
        new(
            applicationId,
            status,
            category,
            verified,
            score,
            submittedMinute is null ? null : BaseTime.AddMinutes(submittedMinute.Value),
            BaseTime.AddMinutes(createdMinute ?? (int)applicationId));

    private static SeatAllocationApplicantResult Applicant(SeatAllocationResult result, long applicationId) =>
        Assert.Single(result.Applicants, applicant => applicant.ApplicationId == applicationId);

    private static void AssertEquivalentResults(SeatAllocationResult expected, SeatAllocationResult actual)
    {
        Assert.Equal(expected.SeatPlan.TotalSeats, actual.SeatPlan.TotalSeats);
        Assert.Equal(expected.SeatPlan.OpenSeats, actual.SeatPlan.OpenSeats);
        Assert.Equal(expected.SeatPlan.OBCSeats, actual.SeatPlan.OBCSeats);
        Assert.Equal(expected.SeatPlan.SCSeats, actual.SeatPlan.SCSeats);
        Assert.Equal(expected.SeatPlan.STSeats, actual.SeatPlan.STSeats);
        Assert.Equal(expected.SeatPlan.EWSSeats, actual.SeatPlan.EWSSeats);
        Assert.Equal(expected.Applicants.Length, actual.Applicants.Length);

        for (var index = 0; index < expected.Applicants.Length; index++)
        {
            var expectedApplicant = expected.Applicants[index];
            var actualApplicant = actual.Applicants[index];
            Assert.Equal(expectedApplicant.ApplicationId, actualApplicant.ApplicationId);
            Assert.Equal(expectedApplicant.Category, actualApplicant.Category);
            Assert.Equal(expectedApplicant.MeritScore, actualApplicant.MeritScore);
            Assert.Equal(expectedApplicant.RankingTimestampUtc, actualApplicant.RankingTimestampUtc);
            Assert.Equal(expectedApplicant.MeritRank, actualApplicant.MeritRank);
            Assert.Equal(expectedApplicant.Outcome, actualApplicant.Outcome);
            Assert.Equal(expectedApplicant.SeatPool, actualApplicant.SeatPool);
            Assert.Equal(expectedApplicant.OpenWaitlistRank, actualApplicant.OpenWaitlistRank);
            Assert.Equal(expectedApplicant.CategoryWaitlistRank, actualApplicant.CategoryWaitlistRank);
        }
    }
}