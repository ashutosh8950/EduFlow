namespace EduFlow.SqlServer.Tests;

public sealed class DockerAvailabilityPolicyTests
{
    [Fact]
    public void AvailableDockerRunsSqlTests()
    {
        Assert.Equal(
            DockerAvailabilityDecision.Run,
            DockerAvailabilityPolicy.Decide(available: true, isCi: false, isRequired: false));
    }

    [Fact]
    public void UnavailableDockerIsSkippedWhenNotRequired()
    {
        Assert.Equal(
            DockerAvailabilityDecision.Skip,
            DockerAvailabilityPolicy.Decide(available: false, isCi: false, isRequired: false));
    }

    [Fact]
    public void UnavailableDockerFailsInCi()
    {
        Assert.Equal(
            DockerAvailabilityDecision.Fail,
            DockerAvailabilityPolicy.Decide(available: false, isCi: true, isRequired: false));
    }

    [Fact]
    public void UnavailableDockerFailsWhenExplicitlyRequired()
    {
        Assert.Equal(
            DockerAvailabilityDecision.Fail,
            DockerAvailabilityPolicy.Decide(available: false, isCi: false, isRequired: true));
    }
}