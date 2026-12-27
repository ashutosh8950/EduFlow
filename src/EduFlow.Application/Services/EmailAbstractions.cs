namespace EduFlow.Application.Services;

public sealed record EmailMessage(
    string To,
    string Subject,
    string TextBody,
    string? HtmlBody = null);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public enum AllocationNotificationKind
{
    OfferCreated,
    OfferPromoted,
    OfferExpired
}

public sealed record AllocationNotificationData(
    AllocationNotificationKind Kind,
    string StudentEmail,
    string StudentName,
    string CourseName,
    string ApplicationNumber,
    DateTimeOffset? OfferDeadlineUtc);

public interface IAllocationNotifier
{
    Task OfferCreatedAsync(AllocationNotificationData data, CancellationToken cancellationToken);
    Task OfferPromotedAsync(AllocationNotificationData data, CancellationToken cancellationToken);
    Task OfferExpiredAsync(AllocationNotificationData data, CancellationToken cancellationToken);
}
