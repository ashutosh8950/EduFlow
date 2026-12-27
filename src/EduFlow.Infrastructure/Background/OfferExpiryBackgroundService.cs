using EduFlow.Application.Services;
using EduFlow.Application.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EduFlow.Infrastructure.Background;

public sealed class OfferExpiryBackgroundService(
    IServiceScopeFactory scopeFactory,
    SeatAllocationOptions options,
    ILogger<OfferExpiryBackgroundService> logger) : BackgroundService
{
    public static int NormalizeSweepMinutes(int minutes) => Math.Max(1, minutes);

    public async Task SweepOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISeatAllocationRepository>();
        var service = scope.ServiceProvider.GetRequiredService<ISeatAllocationService>();
        var courseIds = await repository.GetPublishedCourseIdsAsync(cancellationToken);
        foreach (var courseId in courseIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var actorUserId = await repository.GetPublishedRunActorUserIdAsync(courseId, cancellationToken);
            if (string.IsNullOrWhiteSpace(actorUserId))
            {
                logger.LogWarning("Automatic offer-expiry sweep skipped a course because its published run has no actor.");
                continue;
            }

            var actor = new AllocationActor(
                actorUserId,
                new HashSet<string>([RoleNames.AdmissionsOfficer], StringComparer.Ordinal));
            await service.ExpireOffersAsync(actor, courseId, cancellationToken);
        }
    }

    public async Task<bool> TrySweepOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SweepOnceAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Automatic offer-expiry sweep failed.");
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.AutoExpiryEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(NormalizeSweepMinutes(options.ExpirySweepMinutes)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await TrySweepOnceAsync(stoppingToken);
        }
    }
}
