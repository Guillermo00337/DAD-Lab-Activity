using System.Net;
using System.Net.Http.Json;
using EquipmentBorrowing.Api.Contracts;
using EquipmentBorrowing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EquipmentBorrowing.Tests;

[Collection(Lab6TestCollection.Name)]
public sealed class Lab6FoundationTests(Lab6ApiFixture fixture)
{
    [Fact]
    public async Task TC6_U01_Catalog()
    {
        await fixture.ResetAsync();

        var allResponse = await fixture.Client.GetAsync("/api/v1/equipment");
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        var allEquipment = await allResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(allEquipment);
        Assert.Equal(
            new[]
            {
                ("EQ-001", "Camera", false),
                ("EQ-002", "Laptop", true),
                ("EQ-003", "Projector", true),
                ("EQ-004", "Tablet", false),
                ("EQ-005", "Microphone", false),
                ("EQ-006", "Tripod", true),
                ("EQ-007", "Speaker", true)
            },
            allEquipment.Select(x => (x.EquipmentCode, x.Name, x.IsAvailable)).ToArray());

        await using (var db = await fixture.ContextFactory.CreateDbContextAsync())
        {
            // Remove dependent borrowing rows before equipment and student principals.
            await db.Borrowings.ExecuteDeleteAsync();
            await db.Equipment.ExecuteDeleteAsync();
            await db.Students.ExecuteDeleteAsync();
        }

        var emptyResponse = await fixture.Client.GetAsync("/api/v1/equipment");
        Assert.Equal(HttpStatusCode.OK, emptyResponse.StatusCode);
        var emptyEquipment = await emptyResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(emptyEquipment);
        Assert.Empty(emptyEquipment);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Empty(await freshDb.Borrowings.ToListAsync());
        Assert.Empty(await freshDb.Equipment.ToListAsync());
        Assert.Empty(await freshDb.Students.ToListAsync());
    }

    [Fact]
    public async Task TC6_U02_AvailableFiltering()
    {
        await fixture.ResetAsync();

        var availableResponse = await fixture.Client.GetAsync("/api/v1/equipment?available=true");
        Assert.Equal(HttpStatusCode.OK, availableResponse.StatusCode);
        var available = await availableResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(available);
        Assert.Equal(new[] { "EQ-002", "EQ-003", "EQ-006", "EQ-007" },
            available.Select(x => x.EquipmentCode).Order().ToArray());

        await using (var db = await fixture.ContextFactory.CreateDbContextAsync())
        {
            await db.Equipment.ExecuteUpdateAsync(
                equipment => equipment.SetProperty(x => x.IsAvailable, false));
        }

        var noneAvailableResponse = await fixture.Client.GetAsync("/api/v1/equipment?available=true");
        Assert.Equal(HttpStatusCode.OK, noneAvailableResponse.StatusCode);
        var noneAvailable = await noneAvailableResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(noneAvailable);
        Assert.Empty(noneAvailable);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedEquipment = await freshDb.Equipment.AsNoTracking().ToListAsync();
        Assert.Equal(7, persistedEquipment.Count);
        Assert.All(persistedEquipment, equipment => Assert.False(equipment.IsAvailable));
    }
}
