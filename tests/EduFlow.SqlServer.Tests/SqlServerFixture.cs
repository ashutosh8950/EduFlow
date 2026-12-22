using System.Security.Cryptography;
using EduFlow.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;
using Xunit;

namespace EduFlow.SqlServer.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqlServerTestCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SQL Server integration";
}

public sealed class SqlServerFixture : IAsyncLifetime
{
    private const string Image = "mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04";
    private readonly Lazy<Task<MsSqlContainer>> container;

    public SqlServerFixture()
    {
        container = new Lazy<Task<MsSqlContainer>>(StartContainerAsync);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task<SqlTestDatabase> CreateDatabaseAsync()
    {
        var sqlServer = await container.Value;
        var databaseName = SqlTestDatabaseNameGuard.CreateName();
        SqlTestDatabaseNameGuard.EnsureSafe(databaseName);

        var createResult = await sqlServer.ExecScriptAsync($"CREATE DATABASE [{databaseName}]");
        if (createResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not create throwaway SQL test database: {createResult.Stderr}");
        }

        var connectionString = new SqlConnectionStringBuilder(sqlServer.GetConnectionString())
        {
            InitialCatalog = databaseName,
            TrustServerCertificate = true
        };
        SqlTestDatabaseNameGuard.EnsureSafe(connectionString.InitialCatalog);

        return new SqlTestDatabase(connectionString.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (container.IsValueCreated)
        {
            await (await container.Value).DisposeAsync();
        }
    }

    private static async Task<MsSqlContainer> StartContainerAsync()
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "aA1!";
        var sqlServer = new MsSqlBuilder(Image)
            .WithPassword(password)
            .Build();

        await sqlServer.StartAsync();
        return sqlServer;
    }
}

public sealed record SqlTestDatabase(string ConnectionString)
{
    public ApplicationDbContext CreateContext()
    {
        var connectionString = new SqlConnectionStringBuilder(ConnectionString);
        SqlTestDatabaseNameGuard.EnsureSafe(connectionString.InitialCatalog);

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString.ConnectionString)
            .Options;
        return new ApplicationDbContext(options);
    }
}