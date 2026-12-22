namespace EduFlow.SqlServer.Tests;

internal static class SqlTestDatabaseNameGuard
{
    public const string Prefix = "EduFlowSqlTest_";

    public static string CreateName() => $"{Prefix}{Guid.NewGuid():N}";

    public static void EnsureSafe(string databaseName)
    {
        if (string.Equals(databaseName, "EduFlow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(databaseName, "EduFlowDemo", StringComparison.OrdinalIgnoreCase) ||
            !databaseName.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(databaseName.AsSpan(Prefix.Length), "N", out _))
        {
            throw new InvalidOperationException("SQL integration tests may connect only to generated EduFlowSqlTest databases.");
        }
    }
}