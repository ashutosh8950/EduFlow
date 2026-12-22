namespace EduFlow.SqlServer.Tests;

public sealed class SqlTestDatabaseNameGuardTests
{
    [Fact]
    public void GeneratedNameUsesDedicatedTestPrefix()
    {
        var databaseName = SqlTestDatabaseNameGuard.CreateName();

        SqlTestDatabaseNameGuard.EnsureSafe(databaseName);

        Assert.StartsWith(SqlTestDatabaseNameGuard.Prefix, databaseName, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EduFlow")]
    [InlineData("eduflow")]
    [InlineData("EduFlowDemo")]
    [InlineData("EduFlowSqlTest_not-a-guid")]
    [InlineData("UnrelatedDatabase")]
    public void RejectsProtectedOrUngeneratedDatabaseNames(string databaseName)
    {
        Assert.Throws<InvalidOperationException>(() => SqlTestDatabaseNameGuard.EnsureSafe(databaseName));
    }
}