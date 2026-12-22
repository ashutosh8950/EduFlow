namespace EduFlow.Application.Domain;

public static class AdmissionStatusTransitions
{
    public static IReadOnlyList<AdmissionStatus> GetReviewTargets(AdmissionStatus status) => status switch
    {
        AdmissionStatus.Submitted => [AdmissionStatus.UnderReview],
        AdmissionStatus.UnderReview => [AdmissionStatus.Approved, AdmissionStatus.Rejected],
        _ => []
    };

    public static bool AllowsReviewTransition(AdmissionStatus currentStatus, AdmissionStatus targetStatus) =>
        GetReviewTargets(currentStatus).Contains(targetStatus);
}