using DotNetEnv;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Domain.Constants;

namespace SmartPool.IntegrationTests;

internal static class IntegrationTestDatabase
{
    private const string ConnectionVariable = "ConnectionStrings__DefaultConnection";
    private const string EnvironmentPathVariable = "SMARTPOOL_TEST_ENV_PATH";
    private static readonly SemaphoreSlim InitializationGate = new(1, 1);
    private static readonly object DataSourceGate = new();
    private static NpgsqlDataSource? dataSource;
    private static string? dataSourceConnectionString;
    private static bool initialized;

    public static async Task<DbContextOptions<SmartPoolDbContext>> CreateOptionsAsync()
    {
        var connectionString = GetConnectionString();

        var options = new DbContextOptionsBuilder<SmartPoolDbContext>()
            .UseNpgsql(GetDataSource(connectionString))
            .Options;

        if (IntegrationTestSettings.Bootstrap)
        {
            await InitializeAsync(options);
        }

        return options;
    }

    private static NpgsqlDataSource GetDataSource(string connectionString)
    {
        lock (DataSourceGate)
        {
            if (dataSource is not null)
            {
                if (!string.Equals(dataSourceConnectionString, connectionString, StringComparison.Ordinal))
                    throw new InvalidOperationException("Integration tests cannot switch databases within one process.");
                return dataSource;
            }

            var builder = new NpgsqlDataSourceBuilder(connectionString);
            builder.EnableDynamicJson();
            dataSource = builder.Build();
            dataSourceConnectionString = connectionString;
            return dataSource;
        }
    }

    internal static string GetConnectionString()
    {
        var connectionString = LoadConnectionString();
        ValidateTarget(connectionString);
        return connectionString;
    }

    private static string LoadConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var configuredPath = Environment.GetEnvironmentVariable(EnvironmentPathVariable);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (!File.Exists(configuredPath))
            {
                throw new InvalidOperationException($"{EnvironmentPathVariable} does not identify an existing file.");
            }

            Env.Load(configuredPath);
        }
        return Environment.GetEnvironmentVariable(ConnectionVariable) ?? IntegrationTestSettings.DefaultConnection;
    }

    internal static void ValidateTarget(string connectionString)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        var allowedDatabase = string.Equals(connection.Database, "smartpool_test", StringComparison.Ordinal)
            || System.Text.RegularExpressions.Regex.IsMatch(connection.Database ?? "", "^smartpool_test_[a-f0-9]{32}$");
        if (!string.Equals(connection.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || !allowedDatabase)
        {
            throw new InvalidOperationException(
                "Integration tests require localhost and smartpool_test or an isolated smartpool_test_<32 hex> database.");
        }
    }

    private static async Task InitializeAsync(DbContextOptions<SmartPoolDbContext> options)
    {
        await InitializationGate.WaitAsync();
        try
        {
            if (initialized)
            {
                return;
            }

            await using var context = new SmartPoolDbContext(options);
            await context.Database.ExecuteSqlRawAsync("""
                CREATE EXTENSION IF NOT EXISTS "uuid-ossp";
                CREATE EXTENSION IF NOT EXISTS pgcrypto;
                """);
            await context.Database.EnsureCreatedAsync();
            // EnsureCreated does not install expression indexes defined by SQL migrations.
            await context.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX IF NOT EXISTS ux_swim_classes_name_normalized
                    ON smart_pool.swim_classes (lower(btrim(name)));
                """);
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE smart_pool.tickets ADD COLUMN IF NOT EXISTS remaining_entries integer NULL");

            foreach (var roleName in new[] { "ADMIN", "LIFEGUARD", "SALES", "CUSTOMER" })
            {
                var roleId = Guid.NewGuid();
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO smart_pool.roles (id, name, permissions, is_deleted, created_at, updated_at)
                    SELECT {roleId}, {roleName}, '[]'::jsonb, false, now(), now()
                    WHERE NOT EXISTS (
                        SELECT 1 FROM smart_pool.roles
                        WHERE upper(name) = {roleName} AND is_deleted IS NOT TRUE
                    )
                    """);
            }

            var operatorId = Guid.NewGuid();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO smart_pool.users
                    (id, role_id, username, password_hash, email, phone, status, is_deleted, created_at, updated_at)
                SELECT {operatorId}, role.id, 'ci-test-operator', 'integration-test-only',
                    'ci-test-operator@example.test', '0900000000', 'Active', false, now(), now()
                FROM smart_pool.roles role
                WHERE upper(role.name) = 'ADMIN' AND role.is_deleted IS NOT TRUE
                    AND NOT EXISTS (SELECT 1 FROM smart_pool.users)
                LIMIT 1
                """);

            foreach (var shift in FixedShifts.All)
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO smart_pool.shifts (id, name, start_time, end_time, is_active)
                    SELECT {shift.Id}, {shift.Name}, {shift.StartTime}, {shift.EndTime}, true
                    WHERE NOT EXISTS (
                        SELECT 1 FROM smart_pool.shifts
                        WHERE id = {shift.Id}
                    )
                    """);
            }

            initialized = true;
        }
        finally
        {
            InitializationGate.Release();
        }
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset instant) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => instant;
}
