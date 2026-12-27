using EduFlow.Application.Services;

namespace EduFlow.Infrastructure.Email;

public sealed class AllocationEmailNotifier(IEmailSender emailSender) : IAllocationNotifier
{
    private static string Deadline(AllocationNotificationData data) =>
        data.OfferDeadlineUtc?.ToUniversalTime().ToString("u") ?? "the stated deadline";

    public Task OfferCreatedAsync(AllocationNotificationData data, CancellationToken cancellationToken) =>
        SendAsync(
            data,
            "EduFlow seat offer",
            $"Hello {data.StudentName},\n\nA seat offer is available for {data.CourseName}. Your application reference is {data.ApplicationNumber}.\n\nPlease respond before {Deadline(data)}.\n\nEduFlow",
            cancellationToken);

    public Task OfferPromotedAsync(AllocationNotificationData data, CancellationToken cancellationToken) =>
        SendAsync(
            data,
            "EduFlow waitlist promotion",
            $"Hello {data.StudentName},\n\nYour application {data.ApplicationNumber} has been promoted from the waitlist for {data.CourseName}.\n\nPlease respond before {Deadline(data)}.\n\nEduFlow",
            cancellationToken);

    public Task OfferExpiredAsync(AllocationNotificationData data, CancellationToken cancellationToken) =>
        SendAsync(
            data,
            "EduFlow offer expired",
            $"Hello {data.StudentName},\n\nThe seat offer for application {data.ApplicationNumber} for {data.CourseName} has expired.\n\nEduFlow",
            cancellationToken);

    private Task SendAsync(
        AllocationNotificationData data,
        string subject,
        string textBody,
        CancellationToken cancellationToken) =>
        emailSender.SendAsync(new EmailMessage(data.StudentEmail, subject, textBody), cancellationToken);
}
