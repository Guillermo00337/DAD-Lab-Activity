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

    [Fact]
    public async Task TC6_U03_SingleBorrowing()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-400"];
        int equipmentId = fixture.EquipmentIds["EQ-002"];
        var dueDate = Lab6ApiFixture.D.AddDays(2);

        var createResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = studentId,
                EquipmentId = equipmentId,
                ExpectedReturnDate = dueDate
            });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(created);
        Assert.Equal(studentId, created.StudentId);
        Assert.Equal(equipmentId, created.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, created.BorrowedDate);
        Assert.Equal(dueDate, created.ExpectedReturnDate);
        Assert.Equal("Active", created.Status);
        Assert.Null(created.ReturnedDate);

        Assert.NotNull(createResponse.Headers.Location);
        var locationResponse = await fixture.Client.GetAsync(createResponse.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, locationResponse.StatusCode);
        var fromLocation = await locationResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.Equal(created, fromLocation);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == studentId && x.EquipmentId == equipmentId)
            .ToListAsync();
        var persistedBorrowing = Assert.Single(persistedBorrowings);
        Assert.Equal(created.Id, persistedBorrowing.Id);
        Assert.Equal(Lab6ApiFixture.D, persistedBorrowing.DateBorrowed);
        Assert.Equal(dueDate, persistedBorrowing.ExpectedReturnDate);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persistedBorrowing.Status);
        Assert.Null(persistedBorrowing.DateReturned);

        var persistedEquipment = await freshDb.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == equipmentId);
        Assert.False(persistedEquipment.IsAvailable);
    }

    [Fact]
    public async Task TC6_U04_ActiveBorrowings()
    {
        await fixture.ResetAsync();

        var response = await fixture.Client.GetAsync("/api/v1/borrowings?status=active");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var activeBorrowings = await response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(activeBorrowings);

        int s1Id = fixture.StudentIds["ST-100"];
        int s3Id = fixture.StudentIds["ST-300"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e3Id = fixture.EquipmentIds["EQ-003"];
        int e4Id = fixture.EquipmentIds["EQ-004"];
        int e5Id = fixture.EquipmentIds["EQ-005"];
        int e1BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e1Id}"];
        int e3BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e3Id}"];
        int e4BorrowingId = fixture.BorrowingIds[$"{s3Id}:{e4Id}"];
        int e5BorrowingId = fixture.BorrowingIds[$"{s3Id}:{e5Id}"];

        Assert.Equal(
            new[]
            {
                (e1BorrowingId, s1Id, e1Id, Lab6ApiFixture.D.AddDays(-9), Lab6ApiFixture.D.AddDays(-1), (DateOnly?)null, "Active"),
                (e4BorrowingId, s3Id, e4Id, Lab6ApiFixture.D.AddDays(-7), Lab6ApiFixture.D.AddDays(2), (DateOnly?)null, "Active"),
                (e5BorrowingId, s3Id, e5Id, Lab6ApiFixture.D.AddDays(-7), Lab6ApiFixture.D.AddDays(2), (DateOnly?)null, "Active")
            },
            activeBorrowings.Select(x =>
                (x.Id, x.StudentId, x.EquipmentId, x.BorrowedDate, x.ExpectedReturnDate, x.ReturnedDate, x.Status)).ToArray());
        Assert.DoesNotContain(activeBorrowings, x => x.EquipmentId == e3Id);
        Assert.DoesNotContain(activeBorrowings, x => x.Id == e3BorrowingId);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .OrderBy(x => x.Id)
            .ToListAsync();
        Assert.Equal(4, persistedBorrowings.Count);
        Assert.Equal(3, persistedBorrowings.Count(x => x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active));
        Assert.Equal(1, persistedBorrowings.Count(x => x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Returned));
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e3BorrowingId &&
            x.EquipmentId == e3Id &&
            x.StudentId == s1Id &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Returned &&
            x.DateReturned == Lab6ApiFixture.D.AddDays(-2));
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e1BorrowingId &&
            x.EquipmentId == e1Id &&
            x.StudentId == s1Id &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e4BorrowingId &&
            x.EquipmentId == e4Id &&
            x.StudentId == s3Id &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e5BorrowingId &&
            x.EquipmentId == e5Id &&
            x.StudentId == s3Id &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
    }

    [Fact]
    public async Task TC6_U05_ReturnAndHistory()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-100"];
        int equipmentId = fixture.EquipmentIds["EQ-001"];
        int borrowingId = fixture.BorrowingIds[$"{studentId}:{equipmentId}"];

        var returnResponse = await fixture.Client.PostAsJsonAsync(
            $"/api/v1/borrowings/{borrowingId}/return",
            new EmptyJsonObject());
        Assert.Equal(HttpStatusCode.OK, returnResponse.StatusCode);

        var returned = await returnResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(returned);
        Assert.Equal(borrowingId, returned.Id);
        Assert.Equal(studentId, returned.StudentId);
        Assert.Equal(equipmentId, returned.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), returned.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), returned.ExpectedReturnDate);
        Assert.Equal(Lab6ApiFixture.D, returned.ReturnedDate);
        Assert.Equal("Returned", returned.Status);

        var getResponse = await fixture.Client.GetAsync($"/api/v1/borrowings/{borrowingId}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var fromGet = await getResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.Equal(returned, fromGet);

        var repeatReturnResponse = await fixture.Client.PostAsJsonAsync(
            $"/api/v1/borrowings/{borrowingId}/return",
            new EmptyJsonObject());
        Assert.Equal(HttpStatusCode.Conflict, repeatReturnResponse.StatusCode);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == studentId && x.EquipmentId == equipmentId)
            .ToListAsync();
        var persistedBorrowing = Assert.Single(persistedBorrowings);
        Assert.Equal(borrowingId, persistedBorrowing.Id);
        Assert.Equal(studentId, persistedBorrowing.StudentId);
        Assert.Equal(equipmentId, persistedBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), persistedBorrowing.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), persistedBorrowing.ExpectedReturnDate);
        Assert.Equal(Lab6ApiFixture.D, persistedBorrowing.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Returned, persistedBorrowing.Status);

        var persistedEquipment = await freshDb.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == equipmentId);
        Assert.True(persistedEquipment.IsAvailable);
    }

    [Fact]
    public async Task TC6_U06_AtomicMultiItemSuccess()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-400"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int e6Id = fixture.EquipmentIds["EQ-006"];
        var dueDate = Lab6ApiFixture.D.AddDays(2);

        var response = await fixture.Client.PostAsJsonAsync(
            "/api/v1/checkout-requests",
            new CreateCheckoutRequest
            {
                StudentId = studentId,
                EquipmentIds = new List<int> { e2Id, e6Id },
                ExpectedReturnDate = dueDate
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var checkout = await response.Content.ReadFromJsonAsync<CheckoutResponse>();
        Assert.NotNull(checkout);
        Assert.Equal(2, checkout.Borrowings.Count);

        var e2Borrowing = Assert.Single(checkout.Borrowings, x => x.EquipmentId == e2Id);
        var e6Borrowing = Assert.Single(checkout.Borrowings, x => x.EquipmentId == e6Id);
        Assert.Equal(studentId, e2Borrowing.StudentId);
        Assert.Equal(studentId, e6Borrowing.StudentId);
        Assert.NotEqual(e2Borrowing.Id, e6Borrowing.Id);
        Assert.Equal(Lab6ApiFixture.D, e2Borrowing.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D, e6Borrowing.BorrowedDate);
        Assert.Equal(dueDate, e2Borrowing.ExpectedReturnDate);
        Assert.Equal(dueDate, e6Borrowing.ExpectedReturnDate);
        Assert.Equal("Active", e2Borrowing.Status);
        Assert.Equal("Active", e6Borrowing.Status);
        Assert.Null(e2Borrowing.ReturnedDate);
        Assert.Null(e6Borrowing.ReturnedDate);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == studentId && (x.EquipmentId == e2Id || x.EquipmentId == e6Id))
            .ToListAsync();
        Assert.Equal(2, persistedBorrowings.Count);

        var persistedE2 = Assert.Single(persistedBorrowings, x => x.EquipmentId == e2Id);
        var persistedE6 = Assert.Single(persistedBorrowings, x => x.EquipmentId == e6Id);
        Assert.Equal(e2Borrowing.Id, persistedE2.Id);
        Assert.Equal(e6Borrowing.Id, persistedE6.Id);
        Assert.Equal(Lab6ApiFixture.D, persistedE2.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D, persistedE6.DateBorrowed);
        Assert.Equal(dueDate, persistedE2.ExpectedReturnDate);
        Assert.Equal(dueDate, persistedE6.ExpectedReturnDate);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persistedE2.Status);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persistedE6.Status);
        Assert.Null(persistedE2.DateReturned);
        Assert.Null(persistedE6.DateReturned);

        var persistedE2Equipment = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id);
        var persistedE6Equipment = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e6Id);
        Assert.False(persistedE2Equipment.IsAvailable);
        Assert.False(persistedE6Equipment.IsAvailable);
    }

    [Fact]
    public async Task TC6_U07_StudentHistory()
    {
        await fixture.ResetAsync();

        int s1Id = fixture.StudentIds["ST-100"];
        int s4Id = fixture.StudentIds["ST-400"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e3Id = fixture.EquipmentIds["EQ-003"];
        int e1BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e1Id}"];
        int e3BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e3Id}"];

        var s1Response = await fixture.Client.GetAsync($"/api/v1/students/{s1Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, s1Response.StatusCode);
        var s1History = await s1Response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(s1History);
        Assert.Equal(
            new[]
            {
                (e3BorrowingId, s1Id, e3Id, Lab6ApiFixture.D.AddDays(-8), Lab6ApiFixture.D.AddDays(2), (DateOnly?)Lab6ApiFixture.D.AddDays(-2), "Returned"),
                (e1BorrowingId, s1Id, e1Id, Lab6ApiFixture.D.AddDays(-9), Lab6ApiFixture.D.AddDays(-1), (DateOnly?)null, "Active")
            },
            s1History.Select(x =>
                (x.Id, x.StudentId, x.EquipmentId, x.BorrowedDate, x.ExpectedReturnDate, x.ReturnedDate, x.Status)).ToArray());

        var s4Response = await fixture.Client.GetAsync($"/api/v1/students/{s4Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, s4Response.StatusCode);
        var s4History = await s4Response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(s4History);
        Assert.Empty(s4History);

        var missingStudentResponse = await fixture.Client.GetAsync(
            $"/api/v1/students/{int.MaxValue}/borrowings");
        Assert.Equal(HttpStatusCode.NotFound, missingStudentResponse.StatusCode);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking().ToListAsync();
        Assert.Equal(4, persistedBorrowings.Count);
        Assert.Equal(0, persistedBorrowings.Count(x => x.StudentId == s4Id));
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e1BorrowingId &&
            x.StudentId == s1Id &&
            x.EquipmentId == e1Id &&
            x.DateBorrowed == Lab6ApiFixture.D.AddDays(-9) &&
            x.ExpectedReturnDate == Lab6ApiFixture.D.AddDays(-1) &&
            x.DateReturned is null &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e3BorrowingId &&
            x.StudentId == s1Id &&
            x.EquipmentId == e3Id &&
            x.DateBorrowed == Lab6ApiFixture.D.AddDays(-8) &&
            x.ExpectedReturnDate == Lab6ApiFixture.D.AddDays(2) &&
            x.DateReturned == Lab6ApiFixture.D.AddDays(-2) &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Returned);
    }

    [Fact]
    public async Task TC6_U08_EquipmentHistory()
    {
        await fixture.ResetAsync();

        int s1Id = fixture.StudentIds["ST-100"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int e3Id = fixture.EquipmentIds["EQ-003"];
        int e1BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e1Id}"];
        int e3BorrowingId = fixture.BorrowingIds[$"{s1Id}:{e3Id}"];

        var e1Response = await fixture.Client.GetAsync($"/api/v1/equipment/{e1Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, e1Response.StatusCode);
        var e1History = await e1Response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(e1History);
        var e1Record = Assert.Single(e1History);
        Assert.Equal(e1BorrowingId, e1Record.Id);
        Assert.Equal(s1Id, e1Record.StudentId);
        Assert.Equal(e1Id, e1Record.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), e1Record.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), e1Record.ExpectedReturnDate);
        Assert.Null(e1Record.ReturnedDate);
        Assert.Equal("Active", e1Record.Status);

        var e3Response = await fixture.Client.GetAsync($"/api/v1/equipment/{e3Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, e3Response.StatusCode);
        var e3History = await e3Response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(e3History);
        var e3Record = Assert.Single(e3History);
        Assert.Equal(e3BorrowingId, e3Record.Id);
        Assert.Equal(s1Id, e3Record.StudentId);
        Assert.Equal(e3Id, e3Record.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-8), e3Record.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(2), e3Record.ExpectedReturnDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-2), e3Record.ReturnedDate);
        Assert.Equal("Returned", e3Record.Status);

        var e2Response = await fixture.Client.GetAsync($"/api/v1/equipment/{e2Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, e2Response.StatusCode);
        var e2History = await e2Response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(e2History);
        Assert.Empty(e2History);

        var missingEquipmentResponse = await fixture.Client.GetAsync(
            $"/api/v1/equipment/{int.MaxValue}/borrowings");
        Assert.Equal(HttpStatusCode.NotFound, missingEquipmentResponse.StatusCode);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking().ToListAsync();
        Assert.Equal(4, persistedBorrowings.Count);
        Assert.Equal(0, persistedBorrowings.Count(x => x.EquipmentId == e2Id));
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e1BorrowingId &&
            x.StudentId == s1Id &&
            x.EquipmentId == e1Id &&
            x.DateBorrowed == Lab6ApiFixture.D.AddDays(-9) &&
            x.ExpectedReturnDate == Lab6ApiFixture.D.AddDays(-1) &&
            x.DateReturned is null &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
        Assert.Contains(persistedBorrowings, x =>
            x.Id == e3BorrowingId &&
            x.StudentId == s1Id &&
            x.EquipmentId == e3Id &&
            x.DateBorrowed == Lab6ApiFixture.D.AddDays(-8) &&
            x.ExpectedReturnDate == Lab6ApiFixture.D.AddDays(2) &&
            x.DateReturned == Lab6ApiFixture.D.AddDays(-2) &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Returned);
    }
}
