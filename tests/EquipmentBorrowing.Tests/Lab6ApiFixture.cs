using EquipmentBorrowing.Domain;
using EquipmentBorrowing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace EquipmentBorrowing.Tests;

public sealed class Lab6ApiFixture : IAsyncLifetime
{
    // D is a fixed local calendar date so scenarios do not depend on the machine clock.
    public static readonly DateOnly D = new(2026, 11, 30);

    private string? _previousApiConnectionString;
    private WebApplicationFactory<Program>? _factory;

    public EquipmentBorrowingDbContextFactoryForTests ContextFactory { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;
    public IReadOnlyDictionary<string, int> StudentIds { get; private set; } = null!;
    public IReadOnlyDictionary<string, int> EquipmentIds { get; private set; } = null!;
    public IReadOnlyDictionary<string, int> BorrowingIds { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(
            "EQUIPMENT_BORROWING_TEST_CONNECTION_STRING");

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Set EQUIPMENT_BORROWING_TEST_CONNECTION_STRING to the disposable Lab 6 PostgreSQL database.");

        var parsed = new NpgsqlConnectionStringBuilder(connectionString);
        if (!string.Equals(parsed.Database, "equipment_borrowing_test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "SAFETY CHECK FAILED: Lab 6 tests only run against the equipment_borrowing_test database.");

        _previousApiConnectionString = Environment.GetEnvironmentVariable(
            "EQUIPMENT_BORROWING_CONNECTION_STRING");
        Environment.SetEnvironmentVariable("EQUIPMENT_BORROWING_CONNECTION_STRING", connectionString);

        ContextFactory = new EquipmentBorrowingDbContextFactoryForTests(connectionString);
        await using (var db = await ContextFactory.CreateDbContextAsync())
            await db.Database.MigrateAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedDateTimeProvider(D));
            });
        });
        Client = _factory.CreateClient();
    }

    public async Task ResetAsync()
    {
        await using var db = await ContextFactory.CreateDbContextAsync();

        // The database-name guard above is required before this destructive test-data reset.
        await db.Borrowings.ExecuteDeleteAsync();
        await db.Equipment.ExecuteDeleteAsync();
        await db.Students.ExecuteDeleteAsync();

        var students = new[]
        {
            new Student(0, "ST-100", "Ada", true),
            new Student(0, "ST-200", "Ben", false),
            new Student(0, "ST-300", "Cara", true),
            new Student(0, "ST-400", "Dani", true)
        };
        var equipment = new[]
        {
            new Equipment(0, "EQ-001", "Camera", false),
            new Equipment(0, "EQ-002", "Laptop", true),
            new Equipment(0, "EQ-003", "Projector", true),
            new Equipment(0, "EQ-004", "Tablet", false),
            new Equipment(0, "EQ-005", "Microphone", false),
            new Equipment(0, "EQ-006", "Tripod", true),
            new Equipment(0, "EQ-007", "Speaker", true)
        };

        db.Students.AddRange(students);
        db.Equipment.AddRange(equipment);
        await db.SaveChangesAsync();

        var studentIds = students.ToDictionary(x => x.StudentNumber, x => x.Id);
        var equipmentIds = equipment.ToDictionary(x => x.AssetTag, x => x.Id);
        var activeLoans = new[]
        {
            new Borrowing(0, studentIds["ST-100"], equipmentIds["EQ-001"], D.AddDays(-9), D.AddDays(-1)),
            new Borrowing(0, studentIds["ST-300"], equipmentIds["EQ-004"], D.AddDays(-7), D.AddDays(2)),
            new Borrowing(0, studentIds["ST-300"], equipmentIds["EQ-005"], D.AddDays(-7), D.AddDays(2))
        };
        var returnedLoan = new Borrowing(
            0, studentIds["ST-100"], equipmentIds["EQ-003"], D.AddDays(-8), D.AddDays(2));
        returnedLoan.MarkReturned(D.AddDays(-2));

        db.Borrowings.AddRange(activeLoans);
        db.Borrowings.Add(returnedLoan);
        await db.SaveChangesAsync();

        StudentIds = studentIds;
        EquipmentIds = equipmentIds;
        BorrowingIds = activeLoans.Append(returnedLoan)
            .ToDictionary(x => $"{x.StudentId}:{x.EquipmentId}", x => x.Id);
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();

        Environment.SetEnvironmentVariable(
            "EQUIPMENT_BORROWING_CONNECTION_STRING",
            _previousApiConnectionString);
    }

    private sealed class FixedDateTimeProvider(DateOnly date) : TimeProvider
    {
        private readonly DateTimeOffset _now = new(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
