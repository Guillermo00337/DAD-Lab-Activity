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
    public async Task CatalogEndpoint_UsesRealHttpPipeline_AndResettablePostgresFixture()
    {
        await fixture.ResetAsync();

        var allResponse = await fixture.Client.GetAsync("/api/v1/equipment");
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        var allEquipment = await allResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(allEquipment);
        Assert.Equal(7, allEquipment.Length);

        var availableResponse = await fixture.Client.GetAsync("/api/v1/equipment?available=true");
        Assert.Equal(HttpStatusCode.OK, availableResponse.StatusCode);
        var available = await availableResponse.Content.ReadFromJsonAsync<EquipmentResponse[]>();
        Assert.NotNull(available);
        Assert.Equal(new[] { "EQ-002", "EQ-003", "EQ-006", "EQ-007" },
            available.Select(x => x.EquipmentCode).Order().ToArray());

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(4, await freshDb.Borrowings.CountAsync());
        Assert.Equal(3, await freshDb.Borrowings.CountAsync(x => x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active));
    }
}
