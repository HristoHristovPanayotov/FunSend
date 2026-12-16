using FunSend.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FunSend.IntegrationTests;

/// <summary>
/// Creates one real SQL Server database for the whole run, applies the
/// migrations to it and drops it afterwards.
///
/// These tests exist because the unit tests cannot replace them: the in-memory
/// provider executes LINQ in memory, so it accepts expressions that SQL Server
/// refuses, and it ignores check constraints, unique indexes and delete
/// behaviour entirely. Every defect this project has shipped so far was in
/// that gap.
///
/// Where the server comes from:
/// - the connection string in FUNSEND_TEST_CONNECTION, if it is set (this is
///   what CI uses), or
/// - LocalDB, which is what a Windows development machine has.
///
/// When no server can be reached the tests are skipped rather than failed, so
/// a clone without SQL Server still gets a green `dotnet test`. That is wrong
/// for CI, where a skip would look exactly like a pass, so setting
/// FUNSEND_TEST_REQUIRE_SQLSERVER turns the skip back into a failure.
/// </summary>
[SetUpFixture]
public class SqlServerFixture
{
    public const string ConnectionVariable = "FUNSEND_TEST_CONNECTION";

    public const string RequireVariable = "FUNSEND_TEST_REQUIRE_SQLSERVER";

    private const string LocalDbConnection =
        @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True";

    /// <summary>The connection string of the database created for this run.</summary>
    public static string? ConnectionString { get; private set; }

    /// <summary>Why the tests were skipped, when they were.</summary>
    public static string? SkipReason { get; private set; }

    [OneTimeSetUp]
    public async Task CreateDatabaseAsync()
    {
        var baseConnection = Environment.GetEnvironmentVariable(ConnectionVariable);
        var usingLocalDb = string.IsNullOrWhiteSpace(baseConnection);

        if (usingLocalDb)
        {
            baseConnection = LocalDbConnection;
        }

        var databaseName = $"FunSendTests_{Guid.NewGuid():N}";

        var builder = new SqlConnectionStringBuilder(baseConnection)
        {
            InitialCatalog = databaseName,
            ConnectTimeout = 30
        };

        var candidate = builder.ConnectionString;

        try
        {
            await using var context = CreateContext(candidate);
            await context.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            var reason =
                $"No SQL Server available ({(usingLocalDb ? "LocalDB" : ConnectionVariable)}): " +
                $"{ex.GetType().Name}: {ex.Message}";

            // In CI a silent skip is indistinguishable from a pass, so the
            // build is meant to fail instead.
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RequireVariable)))
            {
                throw new InvalidOperationException(
                    $"{reason}{Environment.NewLine}" +
                    $"{RequireVariable} is set, so these tests may not be skipped.",
                    ex);
            }

            SkipReason = reason;
            return;
        }

        ConnectionString = candidate;
    }

    [OneTimeTearDown]
    public async Task DropDatabaseAsync()
    {
        if (ConnectionString is null)
        {
            return;
        }

        await using var context = CreateContext(ConnectionString);
        await context.Database.EnsureDeletedAsync();
    }

    public static FunSendDbContext CreateContext(string connectionString)
        => new(new DbContextOptionsBuilder<FunSendDbContext>()
            .UseSqlServer(connectionString)
            .Options);
}
