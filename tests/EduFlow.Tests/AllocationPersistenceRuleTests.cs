using System.Collections.Immutable;
using EduFlow.Application.Allocation;
using EduFlow.Application.Domain;
using Xunit;

namespace EduFlow.Tests;

public sealed class AllocationPersistenceRuleTests
{
    private readonly SeatAllocationEngine engine = new();

    [Fact]
    public void EveryAllocationScenarioSatisfiesDatabaseRules()
    {
        var scenarios = new[]
        {
            engine.Allocate(Input(0, 0, 0, 0, 0,
                Candidate(1, ApplicantCategory.General, 100),
                Candidate(2, ApplicantCategory.General, 90),
                Candidate(3, ApplicantCategory.OBC, 80))),
            engine.Allocate(Input(2, 1, 1, 1, 1,
                Candidate(4, ApplicantCategory.General, 100),
                Candidate(5, ApplicantCategory.OBC, 99),
                Candidate(6, ApplicantCategory.SC, 98),
                Candidate(7, ApplicantCategory.ST, 97),
                Candidate(8, ApplicantCategory.EWS, 96),
                Candidate(9, ApplicantCategory.General, 95),
                Candidate(10, ApplicantCategory.OBC, 94))),
            engine.Allocate(Input(0, 0, 0, 0, 0,
                Candidate(11, ApplicantCategory.OBC, 90),
                Candidate(12, ApplicantCategory.SC, 80),
                Candidate(13, ApplicantCategory.ST, 70),
                Candidate(14, ApplicantCategory.EWS, 60))),
            engine.Allocate(Input(1, 0, 0, 0, 0,
                Candidate(15, ApplicantCategory.General, 90),
                Candidate(16, ApplicantCategory.General, 90),
                Candidate(17, ApplicantCategory.OBC, 90)))
        };

        foreach (var result in scenarios)
        {
            AssertDatabaseRules(result);
        }

        var promoted = engine.Promote(
            scenarios[3],
            new ReleasedSeat(AllocationSeatPool.Open, 15));
        AssertDatabaseRules(promoted.Allocation);
    }

    [Fact]
    public void WaitlistedGeneralApplicantHasNoCategoryWaitlistRank()
    {
        var result = engine.Allocate(Input(0, 0, 0, 0, 0,
            Candidate(1, ApplicantCategory.General, 100)));

        var applicant = Assert.Single(result.Applicants);
        Assert.Equal(AllocationOutcome.Waitlisted, applicant.Outcome);
        Assert.Null(applicant.CategoryWaitlistRank);
    }

    [Fact]
    public void WaitlistedGeneralApplicantsHaveDistinctOpenRanksAndNoCategoryRanks()
    {
        var result = engine.Allocate(Input(0, 0, 0, 0, 0,
            Candidate(1, ApplicantCategory.General, 100),
            Candidate(2, ApplicantCategory.General, 90)));

        Assert.Equal([1, 2], result.Applicants.Select(applicant => applicant.OpenWaitlistRank).ToArray());
        Assert.All(result.Applicants, applicant => Assert.Null(applicant.CategoryWaitlistRank));
    }

    private static void AssertDatabaseRules(SeatAllocationResult result)
    {
        Assert.Equal(result.Applicants.Length, result.Applicants.Select(applicant => applicant.ApplicationId).Distinct().Count());

        foreach (var applicant in result.Applicants)
        {
            Assert.True(applicant.MeritRank > 0);

            if (applicant.Outcome == AllocationOutcome.Waitlisted)
            {
                Assert.Null(applicant.SeatPool);
                Assert.True(applicant.OpenWaitlistRank is > 0);
                Assert.True(applicant.CategoryWaitlistRank is null or > 0);
                if (applicant.Category == ApplicantCategory.General)
                {
                    Assert.Null(applicant.CategoryWaitlistRank);
                }
            }
            else
            {
                Assert.Null(applicant.OpenWaitlistRank);
                Assert.Null(applicant.CategoryWaitlistRank);
            }

            if (applicant.Outcome == AllocationOutcome.Allocated)
            {
                Assert.NotNull(applicant.SeatPool);
                if (applicant.Category == ApplicantCategory.General)
                {
                    Assert.Equal(AllocationSeatPool.Open, applicant.SeatPool);
                }
                else if (applicant.SeatPool != AllocationSeatPool.Open)
                {
                    if (applicant.SeatPool is not { } reservedPool)
                    {
                        throw new Xunit.Sdk.XunitException("An allocated reserved applicant must have a seat pool.");
                    }

                    Assert.Equal(applicant.Category.ToString(), reservedPool.ToString());
                }
            }
            else if (applicant.Outcome == AllocationOutcome.Released)
            {
                Assert.Null(applicant.SeatPool);
            }
        }

        var openRanks = result.Applicants
            .Where(applicant => applicant.Outcome == AllocationOutcome.Waitlisted)
            .Select(applicant => applicant.OpenWaitlistRank ?? throw new Xunit.Sdk.XunitException("Waitlisted applicants require an Open waitlist rank."))
            .OrderBy(rank => rank)
            .ToArray();
        Assert.Equal(Enumerable.Range(1, openRanks.Length), openRanks);

        foreach (var category in Enum.GetValues<ApplicantCategory>().Where(category => category != ApplicantCategory.General))
        {
            var categoryRanks = result.Applicants
                .Where(applicant => applicant.Outcome == AllocationOutcome.Waitlisted && applicant.Category == category)
                .Select(applicant => applicant.CategoryWaitlistRank ?? throw new Xunit.Sdk.XunitException("Reserved waitlisted applicants require a category waitlist rank."))
                .OrderBy(rank => rank)
                .ToArray();
            Assert.Equal(Enumerable.Range(1, categoryRanks.Length), categoryRanks);
        }
    }

    private static SeatAllocationInput Input(
        int open,
        int obc,
        int sc,
        int st,
        int ews,
        params SeatAllocationCandidate[] candidates) =>
        new(
            new SeatAllocationSeatPlan(open + obc + sc + st + ews, open, obc, sc, st, ews),
            candidates.ToImmutableArray());

    private static SeatAllocationCandidate Candidate(long id, ApplicantCategory category, decimal score) =>
        new(id, AdmissionStatus.Approved, category, true, score,
            new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero).AddMinutes(id),
            new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero).AddMinutes(id));
}
