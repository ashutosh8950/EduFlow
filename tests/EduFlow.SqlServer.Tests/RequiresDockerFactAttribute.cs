using System.Diagnostics;
using Xunit;

namespace EduFlow.SqlServer.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresDockerFactAttribute : FactAttribute
{
    public RequiresDockerFactAttribute()
    {
        if (!DockerAvailability.IsAvailable)
        {
            Skip = "Docker CLI or daemon is unavailable; SQL Server integration test skipped.";
        }
    }
}

internal static class DockerAvailability
{
    private static readonly Lazy<bool> IsAvailableValue = new(CheckAvailability);

    public static bool IsAvailable => IsAvailableValue.Value;

    private static bool CheckAvailability()
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "docker",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            process.StartInfo.ArgumentList.Add("info");
            process.StartInfo.ArgumentList.Add("--format");
            process.StartInfo.ArgumentList.Add("{{.ServerVersion}}");

            if (!process.Start())
            {
                return false;
            }

            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5_000))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }

            Task.WaitAll(standardOutput, standardError);
            return process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}