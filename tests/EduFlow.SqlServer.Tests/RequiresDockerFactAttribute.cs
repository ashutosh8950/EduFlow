using Docker.DotNet;
using Xunit;

namespace EduFlow.SqlServer.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresDockerFactAttribute : FactAttribute
{
    public RequiresDockerFactAttribute()
    {
        var probeResult = DockerAvailability.ProbeResult;
        var decision = DockerAvailability.Decide(
            probeResult.Available,
            DockerAvailability.IsCi,
            DockerAvailability.IsDockerRequired);

        if (decision == DockerAvailabilityDecision.Skip)
        {
            Skip = DockerAvailability.GetSkipMessage(probeResult);
        }
    }
}

internal enum DockerAvailabilityDecision
{
    Run,
    Skip,
    Fail
}

internal static class DockerAvailabilityPolicy
{
    public static DockerAvailabilityDecision Decide(bool available, bool isCi, bool isRequired)
    {
        if (available)
        {
            return DockerAvailabilityDecision.Run;
        }

        return isCi || isRequired
            ? DockerAvailabilityDecision.Fail
            : DockerAvailabilityDecision.Skip;
    }
}

internal static class DockerAvailability
{
    private static readonly Lazy<DockerProbeResult> ProbeResultValue = new(CheckAvailability);

    public static DockerProbeResult ProbeResult => ProbeResultValue.Value;
    public static bool IsCi => IsTrue(Environment.GetEnvironmentVariable("CI"));
    public static bool IsDockerRequired => IsTrue(Environment.GetEnvironmentVariable("EDUFLOW_REQUIRE_DOCKER"));

    public static DockerAvailabilityDecision Decide(bool available, bool isCi, bool isRequired) =>
        DockerAvailabilityPolicy.Decide(available, isCi, isRequired);

    public static string GetSkipMessage(DockerProbeResult probeResult) =>
        $"Docker API is unavailable after two probes; SQL Server integration test skipped. {probeResult.Diagnostics}";

    public static string GetRequiredFailureMessage(DockerProbeResult probeResult) =>
        $"Docker is required for SQL Server integration tests but the Docker API is unavailable. " +
        $"CI={IsCi}; EDUFLOW_REQUIRE_DOCKER={IsDockerRequired}. {probeResult.Diagnostics}";

    private static DockerProbeResult CheckAvailability()
    {
        var diagnostics = new List<string>();
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var client = new DockerClientBuilder()
                    .WithTimeout(TimeSpan.FromSeconds(30))
                    .Build();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                client.System.PingAsync(timeout.Token).GetAwaiter().GetResult();
                return new DockerProbeResult(true, $"Docker API ping succeeded on attempt {attempt}/2.");
            }
            catch (Exception exception)
            {
                diagnostics.Add($"Attempt {attempt}/2: {exception.GetType().Name}: {exception.Message}");
            }
        }

        return new DockerProbeResult(false, string.Join(" ", diagnostics));
    }

    private static bool IsTrue(string? value) => bool.TryParse(value, out var parsed) && parsed;
}

internal sealed record DockerProbeResult(bool Available, string Diagnostics);