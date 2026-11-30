using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using EquipmentBorrowing.Api.Contracts;
using EquipmentBorrowing.Desktop.Services;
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

    [Fact]
    public async Task TC6_U09_SearchAndOrdering()
    {
        await fixture.ResetAsync();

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

        async Task<BorrowingResponse[]> GetResultsAsync(string query)
        {
            var response = await fixture.Client.GetAsync($"/api/v1/borrowings{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var results = await response.Content.ReadFromJsonAsync<BorrowingResponse[]>();
            Assert.NotNull(results);
            return results;
        }

        var adaSearch = await GetResultsAsync("?search=aDa");
        Assert.Equal(new[] { e1BorrowingId, e3BorrowingId }, adaSearch.Select(x => x.Id).ToArray());
        Assert.All(adaSearch, x => Assert.Equal(s1Id, x.StudentId));

        var studentNumberSearch = await GetResultsAsync("?search=t-10");
        Assert.Equal(new[] { e1BorrowingId, e3BorrowingId }, studentNumberSearch.Select(x => x.Id).ToArray());
        Assert.All(studentNumberSearch, x => Assert.Equal("ST-100", x.StudentNumber));

        var equipmentNameSearch = await GetResultsAsync("?search=oje");
        var projectorBorrowing = Assert.Single(equipmentNameSearch);
        Assert.Equal(e3BorrowingId, projectorBorrowing.Id);
        Assert.Equal("Projector", projectorBorrowing.EquipmentName);

        var noMatches = await GetResultsAsync("?search=no-such-equipment-or-student");
        Assert.Empty(noMatches);

        var allStatuses = await GetResultsAsync("?status=all");
        Assert.Equal(new[] { e1BorrowingId, e3BorrowingId, e4BorrowingId, e5BorrowingId },
            allStatuses.Select(x => x.Id).ToArray());

        var active = await GetResultsAsync("?status=active");
        Assert.Equal(new[] { e1BorrowingId, e4BorrowingId, e5BorrowingId }, active.Select(x => x.Id).ToArray());
        Assert.All(active, x => Assert.Equal("Active", x.Status));

        var returned = await GetResultsAsync("?status=returned");
        Assert.Equal(new[] { e3BorrowingId }, returned.Select(x => x.Id).ToArray());
        Assert.All(returned, x => Assert.Equal("Returned", x.Status));

        var orderingRows = new[]
        {
            (Id: e1BorrowingId, Borrowed: Lab6ApiFixture.D.AddDays(-9), Due: Lab6ApiFixture.D.AddDays(-1)),
            (Id: e3BorrowingId, Borrowed: Lab6ApiFixture.D.AddDays(-8), Due: Lab6ApiFixture.D.AddDays(2)),
            (Id: e4BorrowingId, Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2)),
            (Id: e5BorrowingId, Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2))
        };

        int[] ExpectedOrder(string sort, bool descending)
        {
            if (sort == "expectedReturnDate")
            {
                return (descending
                        ? orderingRows.OrderByDescending(x => x.Due).ThenBy(x => x.Id)
                        : orderingRows.OrderBy(x => x.Due).ThenBy(x => x.Id))
                    .Select(x => x.Id)
                    .ToArray();
            }

            return (descending
                    ? orderingRows.OrderByDescending(x => x.Borrowed).ThenBy(x => x.Id)
                    : orderingRows.OrderBy(x => x.Borrowed).ThenBy(x => x.Id))
                .Select(x => x.Id)
                .ToArray();
        }

        foreach (var sortCase in new[]
        {
            (Sort: "borrowedDate", Direction: "asc", Descending: false),
            (Sort: "borrowedDate", Direction: "desc", Descending: true),
            (Sort: "expectedReturnDate", Direction: "asc", Descending: false),
            (Sort: "expectedReturnDate", Direction: "desc", Descending: true)
        })
        {
            var sorted = await GetResultsAsync(
                $"?sort={sortCase.Sort}&direction={sortCase.Direction}");
            Assert.Equal(
                ExpectedOrder(sortCase.Sort, sortCase.Descending),
                sorted.Select(x => x.Id).ToArray());
        }

        var combined = await GetResultsAsync(
            "?search=ADA&status=returned&sort=expectedReturnDate&direction=desc");
        var combinedRecord = Assert.Single(combined);
        Assert.Equal(e3BorrowingId, combinedRecord.Id);
        Assert.Equal(s1Id, combinedRecord.StudentId);
        Assert.Equal(e3Id, combinedRecord.EquipmentId);
        Assert.Equal("Returned", combinedRecord.Status);

        // A clean request after filtering represents clearing/resetting the search criteria.
        var reset = await GetResultsAsync(string.Empty);
        Assert.Equal(new[] { e1BorrowingId, e3BorrowingId, e4BorrowingId, e5BorrowingId },
            reset.Select(x => x.Id).ToArray());

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persisted = await freshDb.Borrowings.AsNoTracking()
            .OrderBy(x => x.Id)
            .Select(x => new
            {
                x.Id,
                x.StudentId,
                x.EquipmentId,
                x.DateBorrowed,
                x.ExpectedReturnDate,
                x.DateReturned,
                x.Status
            })
            .ToListAsync();
        Assert.Equal(4, persisted.Count);
        Assert.Equal(
            new[]
            {
                (Id: e1BorrowingId, StudentId: s1Id, EquipmentId: e1Id,
                    Borrowed: Lab6ApiFixture.D.AddDays(-9), Due: Lab6ApiFixture.D.AddDays(-1),
                    Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active),
                (Id: e3BorrowingId, StudentId: s1Id, EquipmentId: e3Id,
                    Borrowed: Lab6ApiFixture.D.AddDays(-8), Due: Lab6ApiFixture.D.AddDays(2),
                    Returned: (DateOnly?)Lab6ApiFixture.D.AddDays(-2), Status: EquipmentBorrowing.Domain.BorrowingStatus.Returned),
                (Id: e4BorrowingId, StudentId: s3Id, EquipmentId: e4Id,
                    Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2),
                    Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active),
                (Id: e5BorrowingId, StudentId: s3Id, EquipmentId: e5Id,
                    Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2),
                    Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active)
            }.OrderBy(x => x.Id).ToArray(),
            persisted.Select(x =>
                (Id: x.Id, StudentId: x.StudentId, EquipmentId: x.EquipmentId,
                    Borrowed: x.DateBorrowed, Due: x.ExpectedReturnDate,
                    Returned: x.DateReturned, Status: x.Status)).ToArray());
    }

    [Fact]
    public async Task TC6_U12_RegisterStudent()
    {
        await fixture.ResetAsync();

        const string studentNumber = "ST-500";
        const string fullName = "Eli Navarro";
        const string contact = "eli.navarro@example.edu";

        var createResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/students",
            new CreateStudentRequest
            {
                StudentNumber = studentNumber,
                FullName = fullName,
                Contact = contact
            });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.NotNull(createResponse.Headers.Location);
        var created = await createResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(created);
        Assert.True(created.Id > 0);
        Assert.Equal(studentNumber, created.StudentNumber);
        Assert.Equal(fullName, created.FullName);
        Assert.Equal(contact, created.Contact);
        Assert.True(created.IsEligible);

        var locationResponse = await fixture.Client.GetAsync(createResponse.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, locationResponse.StatusCode);
        var fromLocation = await locationResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.Equal(created, fromLocation);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(5, await freshDb.Students.CountAsync());
        var persistedMatches = await freshDb.Students.AsNoTracking()
            .Where(x => x.StudentNumber == studentNumber)
            .ToListAsync();
        var persisted = Assert.Single(persistedMatches);
        Assert.Equal(created.Id, persisted.Id);
        Assert.Equal(studentNumber, persisted.StudentNumber);
        Assert.Equal(fullName, persisted.FullName);
        Assert.Equal(contact, persisted.ContactInformation);
        Assert.True(persisted.IsAllowedToBorrow);
    }

    [Fact]
    public async Task TC6_U13_UpdateStudent()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-100"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e3Id = fixture.EquipmentIds["EQ-003"];
        int e1BorrowingId = fixture.BorrowingIds[$"{studentId}:{e1Id}"];
        int e3BorrowingId = fixture.BorrowingIds[$"{studentId}:{e3Id}"];

        var matchingSearchResponse = await fixture.Client.GetAsync(
            "/api/v1/students?search=ST-100");
        Assert.Equal(HttpStatusCode.OK, matchingSearchResponse.StatusCode);
        var matchingStudents = await matchingSearchResponse.Content.ReadFromJsonAsync<StudentResponse[]>();
        Assert.NotNull(matchingStudents);
        var matchingStudent = Assert.Single(matchingStudents);
        Assert.Equal(studentId, matchingStudent.Id);
        Assert.Equal("ST-100", matchingStudent.StudentNumber);

        var noMatchResponse = await fixture.Client.GetAsync(
            "/api/v1/students?search=no-such-student");
        Assert.Equal(HttpStatusCode.OK, noMatchResponse.StatusCode);
        var noMatches = await noMatchResponse.Content.ReadFromJsonAsync<StudentResponse[]>();
        Assert.NotNull(noMatches);
        Assert.Empty(noMatches);

        var getStudentResponse = await fixture.Client.GetAsync($"/api/v1/students/{studentId}");
        Assert.Equal(HttpStatusCode.OK, getStudentResponse.StatusCode);
        var originalStudent = await getStudentResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(originalStudent);
        Assert.Equal(studentId, originalStudent.Id);
        Assert.Equal("Ada", originalStudent.FullName);

        const string updatedName = "Ada Reyes";
        const string updatedContact = "ada.reyes.updated@example.edu";
        var updateResponse = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{studentId}",
            new UpdateStudentRequest
            {
                StudentNumber = "ST-100",
                FullName = updatedName,
                Contact = updatedContact
            });
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updatedStudent = await updateResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(updatedStudent);
        Assert.Equal(studentId, updatedStudent.Id);
        Assert.Equal("ST-100", updatedStudent.StudentNumber);
        Assert.Equal(updatedName, updatedStudent.FullName);
        Assert.Equal(updatedContact, updatedStudent.Contact);
        Assert.True(updatedStudent.IsEligible);

        var historyResponse = await fixture.Client.GetAsync(
            $"/api/v1/students/{studentId}/borrowings");
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        var history = await historyResponse.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(history);
        Assert.Equal(
            new[]
            {
                (e3BorrowingId, studentId, e3Id, Lab6ApiFixture.D.AddDays(-8), Lab6ApiFixture.D.AddDays(2), (DateOnly?)Lab6ApiFixture.D.AddDays(-2), "Returned"),
                (e1BorrowingId, studentId, e1Id, Lab6ApiFixture.D.AddDays(-9), Lab6ApiFixture.D.AddDays(-1), (DateOnly?)null, "Active")
            },
            history.Select(x =>
                (x.Id, x.StudentId, x.EquipmentId, x.BorrowedDate, x.ExpectedReturnDate, x.ReturnedDate, x.Status)).ToArray());

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedStudent = await freshDb.Students.AsNoTracking()
            .SingleAsync(x => x.Id == studentId);
        Assert.Equal("ST-100", persistedStudent.StudentNumber);
        Assert.Equal(updatedName, persistedStudent.FullName);
        Assert.Equal(updatedContact, persistedStudent.ContactInformation);
        Assert.True(persistedStudent.IsAllowedToBorrow);

        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == studentId)
            .OrderByDescending(x => x.DateBorrowed)
            .ThenBy(x => x.Id)
            .ToListAsync();
        Assert.Equal(2, persistedBorrowings.Count);
        Assert.Equal(
            new[]
            {
                (e3BorrowingId, studentId, e3Id, Lab6ApiFixture.D.AddDays(-8), Lab6ApiFixture.D.AddDays(2), (DateOnly?)Lab6ApiFixture.D.AddDays(-2), EquipmentBorrowing.Domain.BorrowingStatus.Returned),
                (e1BorrowingId, studentId, e1Id, Lab6ApiFixture.D.AddDays(-9), Lab6ApiFixture.D.AddDays(-1), (DateOnly?)null, EquipmentBorrowing.Domain.BorrowingStatus.Active)
            },
            persistedBorrowings.Select(x =>
                (x.Id, x.StudentId, x.EquipmentId, x.DateBorrowed, x.ExpectedReturnDate, x.DateReturned, x.Status)).ToArray());
    }

    [Fact]
    public async Task TC6_U14_EligibilityTransitions()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-100"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int originalBorrowingId = fixture.BorrowingIds[$"{studentId}:{e1Id}"];
        var dueDate = Lab6ApiFixture.D.AddDays(2);

        var restrictResponse = await fixture.Client.PatchAsJsonAsync(
            $"/api/v1/students/{studentId}/eligibility",
            new SetEligibilityRequest { IsEligible = false });
        Assert.Equal(HttpStatusCode.OK, restrictResponse.StatusCode);
        var restrictedStudent = await restrictResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(restrictedStudent);
        Assert.Equal(studentId, restrictedStudent.Id);
        Assert.False(restrictedStudent.IsEligible);

        var blockedCheckoutResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = studentId,
                EquipmentId = e2Id,
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Conflict, blockedCheckoutResponse.StatusCode);

        await using (var failedCheckoutDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var s1Borrowings = await failedCheckoutDb.Borrowings.AsNoTracking()
                .Where(x => x.StudentId == studentId)
                .ToListAsync();
            Assert.Equal(2, s1Borrowings.Count);
            Assert.DoesNotContain(s1Borrowings, x => x.EquipmentId == e2Id);
            var e2 = await failedCheckoutDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id);
            Assert.True(e2.IsAvailable);
            var student = await failedCheckoutDb.Students.AsNoTracking().SingleAsync(x => x.Id == studentId);
            Assert.False(student.IsAllowedToBorrow);
            Assert.Contains(s1Borrowings, x =>
                x.Id == originalBorrowingId &&
                x.EquipmentId == e1Id &&
                x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);
        }

        var returnResponse = await fixture.Client.PostAsJsonAsync(
            $"/api/v1/borrowings/{originalBorrowingId}/return",
            new EmptyJsonObject());
        Assert.Equal(HttpStatusCode.OK, returnResponse.StatusCode);
        var returnedBorrowing = await returnResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(returnedBorrowing);
        Assert.Equal(originalBorrowingId, returnedBorrowing.Id);
        Assert.Equal(studentId, returnedBorrowing.StudentId);
        Assert.Equal(e1Id, returnedBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, returnedBorrowing.ReturnedDate);
        Assert.Equal("Returned", returnedBorrowing.Status);

        var permitResponse = await fixture.Client.PatchAsJsonAsync(
            $"/api/v1/students/{studentId}/eligibility",
            new SetEligibilityRequest { IsEligible = true });
        Assert.Equal(HttpStatusCode.OK, permitResponse.StatusCode);
        var eligibleStudent = await permitResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(eligibleStudent);
        Assert.Equal(studentId, eligibleStudent.Id);
        Assert.True(eligibleStudent.IsEligible);

        var checkoutResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = studentId,
                EquipmentId = e2Id,
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Created, checkoutResponse.StatusCode);
        var newBorrowing = await checkoutResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(newBorrowing);
        Assert.True(newBorrowing.Id > 0);
        Assert.NotEqual(originalBorrowingId, newBorrowing.Id);
        Assert.Equal(studentId, newBorrowing.StudentId);
        Assert.Equal(e2Id, newBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, newBorrowing.BorrowedDate);
        Assert.Equal(dueDate, newBorrowing.ExpectedReturnDate);
        Assert.Equal("Active", newBorrowing.Status);
        Assert.Null(newBorrowing.ReturnedDate);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedStudent = await freshDb.Students.AsNoTracking()
            .SingleAsync(x => x.Id == studentId);
        Assert.True(persistedStudent.IsAllowedToBorrow);

        var persistedS1Borrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == studentId)
            .ToListAsync();
        Assert.Equal(3, persistedS1Borrowings.Count);
        Assert.Contains(persistedS1Borrowings, x =>
            x.Id == originalBorrowingId &&
            x.EquipmentId == e1Id &&
            x.DateBorrowed == Lab6ApiFixture.D.AddDays(-9) &&
            x.ExpectedReturnDate == Lab6ApiFixture.D.AddDays(-1) &&
            x.DateReturned == Lab6ApiFixture.D &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Returned);
        Assert.Contains(persistedS1Borrowings, x =>
            x.Id == newBorrowing.Id &&
            x.EquipmentId == e2Id &&
            x.DateBorrowed == Lab6ApiFixture.D &&
            x.ExpectedReturnDate == dueDate &&
            x.DateReturned is null &&
            x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active);

        var persistedE1 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e1Id);
        var persistedE2 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id);
        Assert.True(persistedE1.IsAvailable);
        Assert.False(persistedE2.IsAvailable);
    }

    [Fact]
    public async Task TC6_U15_RegisterEquipment()
    {
        await fixture.ResetAsync();

        const string equipmentCode = "EQ-008";
        const string name = "Whiteboard";
        const string description = "Mobile classroom whiteboard";

        var createResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/equipment",
            new CreateEquipmentRequest
            {
                EquipmentCode = equipmentCode,
                Name = name,
                Description = description
            });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.NotNull(createResponse.Headers.Location);
        var created = await createResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(created);
        Assert.True(created.Id > 0);
        Assert.Equal(equipmentCode, created.EquipmentCode);
        Assert.Equal(name, created.Name);
        Assert.Equal(description, created.Description);
        Assert.True(created.IsAvailable);

        var locationResponse = await fixture.Client.GetAsync(createResponse.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, locationResponse.StatusCode);
        var fromLocation = await locationResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.Equal(created, fromLocation);

        var duplicateResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/equipment",
            new CreateEquipmentRequest
            {
                EquipmentCode = "EQ-001",
                Name = "Duplicate Camera",
                Description = "This duplicate must not be saved"
            });
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(8, await freshDb.Equipment.CountAsync());
        var registeredMatches = await freshDb.Equipment.AsNoTracking()
            .Where(x => x.AssetTag == equipmentCode)
            .ToListAsync();
        var persisted = Assert.Single(registeredMatches);
        Assert.Equal(created.Id, persisted.Id);
        Assert.Equal(name, persisted.Name);
        Assert.Equal(description, persisted.Description);
        Assert.True(persisted.IsAvailable);

        var originalEquipment = await freshDb.Equipment.AsNoTracking()
            .Where(x => x.AssetTag == "EQ-001")
            .ToListAsync();
        var original = Assert.Single(originalEquipment);
        Assert.Equal("Camera", original.Name);
        Assert.Null(original.Description);
        Assert.False(original.IsAvailable);
    }

    [Fact]
    public async Task TC6_U16_UpdateEquipment()
    {
        await fixture.ResetAsync();

        int studentId = fixture.StudentIds["ST-100"];
        int equipmentId = fixture.EquipmentIds["EQ-001"];
        int borrowingId = fixture.BorrowingIds[$"{studentId}:{equipmentId}"];
        const string updatedName = "Updated Camera";
        const string updatedDescription = "Mirrorless camera with updated description";

        var updateResponse = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{equipmentId}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = "EQ-001",
                Name = updatedName,
                Description = updatedDescription
            });
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updatedEquipment = await updateResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(updatedEquipment);
        Assert.Equal(equipmentId, updatedEquipment.Id);
        Assert.Equal("EQ-001", updatedEquipment.EquipmentCode);
        Assert.Equal(updatedName, updatedEquipment.Name);
        Assert.Equal(updatedDescription, updatedEquipment.Description);
        Assert.False(updatedEquipment.IsAvailable);

        var historyResponse = await fixture.Client.GetAsync(
            $"/api/v1/equipment/{equipmentId}/borrowings");
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        var history = await historyResponse.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(history);
        var historicalBorrowing = Assert.Single(history);
        Assert.Equal(borrowingId, historicalBorrowing.Id);
        Assert.Equal(studentId, historicalBorrowing.StudentId);
        Assert.Equal(equipmentId, historicalBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), historicalBorrowing.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), historicalBorrowing.ExpectedReturnDate);
        Assert.Null(historicalBorrowing.ReturnedDate);
        Assert.Equal("Active", historicalBorrowing.Status);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedEquipment = await freshDb.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == equipmentId);
        Assert.Equal("EQ-001", persistedEquipment.AssetTag);
        Assert.Equal(updatedName, persistedEquipment.Name);
        Assert.Equal(updatedDescription, persistedEquipment.Description);
        Assert.False(persistedEquipment.IsAvailable);

        var persistedBorrowings = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.EquipmentId == equipmentId)
            .ToListAsync();
        var persistedBorrowing = Assert.Single(persistedBorrowings);
        Assert.Equal(borrowingId, persistedBorrowing.Id);
        Assert.Equal(studentId, persistedBorrowing.StudentId);
        Assert.Equal(equipmentId, persistedBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), persistedBorrowing.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), persistedBorrowing.ExpectedReturnDate);
        Assert.Null(persistedBorrowing.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persistedBorrowing.Status);
    }

    [Fact]
    public async Task TC6_E01_NormalizedUniqueness()
    {
        await fixture.ResetAsync();

        int s1Id = fixture.StudentIds["ST-100"];
        int s2Id = fixture.StudentIds["ST-200"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e2Id = fixture.EquipmentIds["EQ-002"];

        var createStudentDuplicate = await fixture.Client.PostAsJsonAsync(
            "/api/v1/students",
            new CreateStudentRequest
            {
                StudentNumber = "  st-100  ",
                FullName = "Duplicate Student",
                Contact = "duplicate.student@example.edu"
            });
        Assert.Equal(HttpStatusCode.Conflict, createStudentDuplicate.StatusCode);

        var updateStudentDuplicate = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{s2Id}",
            new UpdateStudentRequest
            {
                StudentNumber = " ST-100 ",
                FullName = "Ben Updated",
                Contact = "ben.updated@example.edu"
            });
        Assert.Equal(HttpStatusCode.Conflict, updateStudentDuplicate.StatusCode);

        var createEquipmentDuplicate = await fixture.Client.PostAsJsonAsync(
            "/api/v1/equipment",
            new CreateEquipmentRequest
            {
                EquipmentCode = " eq-001 ",
                Name = "Duplicate Camera",
                Description = "Duplicate asset tag"
            });
        Assert.Equal(HttpStatusCode.Conflict, createEquipmentDuplicate.StatusCode);

        var updateEquipmentDuplicate = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e2Id}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = " EQ-001 ",
                Name = "Updated Laptop",
                Description = "Must retain its original asset code"
            });
        Assert.Equal(HttpStatusCode.Conflict, updateEquipmentDuplicate.StatusCode);

        string duplicateStudentNumber = "  St-100 ";
        await using (var directStudentDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var violation = await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
                await directStudentDb.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO \"Students\" (\"StudentNumber\", \"FullName\", \"IsAllowedToBorrow\") VALUES ({duplicateStudentNumber}, {"Direct SQL duplicate"}, {true})"));
            Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, violation.SqlState);
            Assert.Equal("UX_Students_StudentNumber_Normalized", violation.ConstraintName);
        }

        string duplicateEquipmentCode = " eq-001  ";
        await using (var directEquipmentDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var violation = await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
                await directEquipmentDb.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO \"Equipment\" (\"AssetTag\", \"Name\", \"IsAvailable\") VALUES ({duplicateEquipmentCode}, {"Direct SQL duplicate"}, {true})"));
            Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, violation.SqlState);
            Assert.Equal("UX_Equipment_AssetTag_Normalized", violation.ConstraintName);
        }

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(4, await freshDb.Students.CountAsync());
        Assert.Equal(7, await freshDb.Equipment.CountAsync());
        Assert.Equal(4, await freshDb.Borrowings.CountAsync());

        var studentNumbers = await freshDb.Students.AsNoTracking()
            .Select(x => x.StudentNumber)
            .ToListAsync();
        Assert.Single(studentNumbers,
            x => string.Equals(x.Trim(), "ST-100", StringComparison.OrdinalIgnoreCase));

        var equipmentCodes = await freshDb.Equipment.AsNoTracking()
            .Select(x => x.AssetTag)
            .ToListAsync();
        Assert.Single(equipmentCodes,
            x => string.Equals(x.Trim(), "EQ-001", StringComparison.OrdinalIgnoreCase));

        var s1 = await freshDb.Students.AsNoTracking().SingleAsync(x => x.Id == s1Id);
        var s2 = await freshDb.Students.AsNoTracking().SingleAsync(x => x.Id == s2Id);
        Assert.Equal("ST-100", s1.StudentNumber);
        Assert.Equal("Ada", s1.FullName);
        Assert.True(s1.IsAllowedToBorrow);
        Assert.Equal("ST-200", s2.StudentNumber);
        Assert.Equal("Ben", s2.FullName);
        Assert.False(s2.IsAllowedToBorrow);

        var e1 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e1Id);
        var e2 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id);
        Assert.Equal("EQ-001", e1.AssetTag);
        Assert.Equal("Camera", e1.Name);
        Assert.False(e1.IsAvailable);
        Assert.Equal("EQ-002", e2.AssetTag);
        Assert.Equal("Laptop", e2.Name);
        Assert.True(e2.IsAvailable);
    }

    [Fact]
    public async Task TC6_E02_LimitBoundaries()
    {
        var dueDate = Lab6ApiFixture.D.AddDays(2);

        // E02a: S3 already has two active loans, so one more reaches the limit of three.
        await fixture.ResetAsync();
        int s3Id = fixture.StudentIds["ST-300"];
        int e2Id = fixture.EquipmentIds["EQ-002"];

        var singleResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = s3Id,
                EquipmentId = e2Id,
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Created, singleResponse.StatusCode);
        var singleBorrowing = await singleResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(singleBorrowing);
        Assert.Equal(s3Id, singleBorrowing.StudentId);
        Assert.Equal(e2Id, singleBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, singleBorrowing.BorrowedDate);
        Assert.Equal(dueDate, singleBorrowing.ExpectedReturnDate);
        Assert.Equal("Active", singleBorrowing.Status);
        Assert.Null(singleBorrowing.ReturnedDate);

        await using (var singleDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(3, await singleDb.Borrowings.CountAsync(x =>
                x.StudentId == s3Id && x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active));
            var persisted = await singleDb.Borrowings.AsNoTracking()
                .SingleAsync(x => x.Id == singleBorrowing.Id);
            Assert.Equal(Lab6ApiFixture.D, persisted.DateBorrowed);
            Assert.Equal(dueDate, persisted.ExpectedReturnDate);
            Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persisted.Status);
            Assert.False(await singleDb.Equipment.AsNoTracking()
                .Where(x => x.Id == e2Id)
                .Select(x => x.IsAvailable)
                .SingleAsync());
        }

        // E02b: S1 has one active loan; checking out two items reaches the limit of three.
        await fixture.ResetAsync();
        int s1Id = fixture.StudentIds["ST-100"];
        e2Id = fixture.EquipmentIds["EQ-002"];
        int e6Id = fixture.EquipmentIds["EQ-006"];

        var multiResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/checkout-requests",
            new CreateCheckoutRequest
            {
                StudentId = s1Id,
                EquipmentIds = new List<int> { e2Id, e6Id },
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Created, multiResponse.StatusCode);
        var multiCheckout = await multiResponse.Content.ReadFromJsonAsync<CheckoutResponse>();
        Assert.NotNull(multiCheckout);
        Assert.Equal(2, multiCheckout.Borrowings.Count);
        var multiE2 = Assert.Single(multiCheckout.Borrowings, x => x.EquipmentId == e2Id);
        var multiE6 = Assert.Single(multiCheckout.Borrowings, x => x.EquipmentId == e6Id);
        Assert.Equal(s1Id, multiE2.StudentId);
        Assert.Equal(s1Id, multiE6.StudentId);
        Assert.NotEqual(multiE2.Id, multiE6.Id);
        Assert.Equal(Lab6ApiFixture.D, multiE2.BorrowedDate);
        Assert.Equal(Lab6ApiFixture.D, multiE6.BorrowedDate);
        Assert.Equal(dueDate, multiE2.ExpectedReturnDate);
        Assert.Equal(dueDate, multiE6.ExpectedReturnDate);
        Assert.Equal("Active", multiE2.Status);
        Assert.Equal("Active", multiE6.Status);

        await using (var multiDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(3, await multiDb.Borrowings.CountAsync(x =>
                x.StudentId == s1Id && x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active));
            var persistedMulti = await multiDb.Borrowings.AsNoTracking()
                .Where(x => x.Id == multiE2.Id || x.Id == multiE6.Id)
                .ToListAsync();
            Assert.Equal(2, persistedMulti.Count);
            Assert.All(persistedMulti, borrowing =>
            {
                Assert.Equal(s1Id, borrowing.StudentId);
                Assert.Equal(Lab6ApiFixture.D, borrowing.DateBorrowed);
                Assert.Equal(dueDate, borrowing.ExpectedReturnDate);
                Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, borrowing.Status);
            });
            var availableValues = await multiDb.Equipment.AsNoTracking()
                .Where(x => x.Id == e2Id || x.Id == e6Id)
                .Select(x => x.IsAvailable)
                .ToListAsync();
            Assert.Equal(2, availableValues.Count);
            Assert.All(availableValues, available => Assert.False(available));
        }

        // E02c: S3 is already at two active loans; two more must fail without partial writes.
        await fixture.ResetAsync();
        s3Id = fixture.StudentIds["ST-300"];
        e2Id = fixture.EquipmentIds["EQ-002"];
        e6Id = fixture.EquipmentIds["EQ-006"];

        var overLimitResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/checkout-requests",
            new CreateCheckoutRequest
            {
                StudentId = s3Id,
                EquipmentIds = new List<int> { e2Id, e6Id },
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Conflict, overLimitResponse.StatusCode);

        await using var overLimitDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(4, await overLimitDb.Borrowings.CountAsync());
        Assert.Equal(2, await overLimitDb.Borrowings.CountAsync(x =>
            x.StudentId == s3Id && x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active));
        Assert.Empty(await overLimitDb.Borrowings.AsNoTracking()
            .Where(x => x.EquipmentId == e2Id || x.EquipmentId == e6Id)
            .ToListAsync());
        var unchangedEquipment = await overLimitDb.Equipment.AsNoTracking()
            .Where(x => x.Id == e2Id || x.Id == e6Id)
            .ToListAsync();
        Assert.Equal(2, unchangedEquipment.Count);
        Assert.All(unchangedEquipment, equipment => Assert.True(equipment.IsAvailable));
    }

    [Fact]
    public async Task TC6_E03_ProtocolErrors()
    {
        await fixture.ResetAsync();

        async Task AssertSafeErrorBodyAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Exception", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\r\n   at ", body, StringComparison.OrdinalIgnoreCase);
        }

        async Task<ApiError> ReadApiErrorAsync(HttpResponseMessage response)
        {
            var error = await response.Content.ReadFromJsonAsync<ApiError>();
            Assert.NotNull(error);
            Assert.False(string.IsNullOrWhiteSpace(error.Code));
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
            return error;
        }

        using var malformedJsonRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/students")
        {
            Content = new StringContent("{", System.Text.Encoding.UTF8, "application/json")
        };
        var malformedJsonResponse = await fixture.Client.SendAsync(malformedJsonRequest);
        Assert.Equal(HttpStatusCode.BadRequest, malformedJsonResponse.StatusCode);
        Assert.Equal("validation_error", (await ReadApiErrorAsync(malformedJsonResponse)).Code);
        await AssertSafeErrorBodyAsync(malformedJsonResponse);

        var invalidFieldsResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/students",
            new CreateStudentRequest { StudentNumber = null, FullName = " " });
        Assert.Equal(HttpStatusCode.BadRequest, invalidFieldsResponse.StatusCode);
        Assert.Equal("validation_error", (await ReadApiErrorAsync(invalidFieldsResponse)).Code);
        await AssertSafeErrorBodyAsync(invalidFieldsResponse);

        int s4Id = fixture.StudentIds["ST-400"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        var invalidDateResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = s4Id,
                EquipmentId = e2Id,
                ExpectedReturnDate = Lab6ApiFixture.D
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidDateResponse.StatusCode);
        Assert.Equal("validation_error", (await ReadApiErrorAsync(invalidDateResponse)).Code);
        await AssertSafeErrorBodyAsync(invalidDateResponse);

        var missingStudentResponse = await fixture.Client.GetAsync(
            $"/api/v1/students/{int.MaxValue}");
        Assert.Equal(HttpStatusCode.NotFound, missingStudentResponse.StatusCode);
        Assert.Equal("not_found", (await ReadApiErrorAsync(missingStudentResponse)).Code);
        await AssertSafeErrorBodyAsync(missingStudentResponse);

        var unknownRouteResponse = await fixture.Client.GetAsync("/api/v1/unknown-lab6-route");
        Assert.Equal(HttpStatusCode.NotFound, unknownRouteResponse.StatusCode);
        await AssertSafeErrorBodyAsync(unknownRouteResponse);

        var wrongMethodResponse = await fixture.Client.PutAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = s4Id,
                EquipmentId = e2Id,
                ExpectedReturnDate = Lab6ApiFixture.D.AddDays(2)
            });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethodResponse.StatusCode);
        await AssertSafeErrorBodyAsync(wrongMethodResponse);

        int s1Id = fixture.StudentIds["ST-100"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        var businessConflictResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = s4Id,
                EquipmentId = e1Id,
                ExpectedReturnDate = Lab6ApiFixture.D.AddDays(2)
            });
        Assert.Equal(HttpStatusCode.Conflict, businessConflictResponse.StatusCode);
        Assert.Equal("conflict", (await ReadApiErrorAsync(businessConflictResponse)).Code);
        await AssertSafeErrorBodyAsync(businessConflictResponse);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(4, await freshDb.Students.CountAsync());
        Assert.Equal(7, await freshDb.Equipment.CountAsync());
        Assert.Equal(4, await freshDb.Borrowings.CountAsync());
        Assert.Equal(0, await freshDb.Borrowings.CountAsync(x => x.StudentId == s4Id));

        int s3Id = fixture.StudentIds["ST-300"];
        int e3Id = fixture.EquipmentIds["EQ-003"];
        int e4Id = fixture.EquipmentIds["EQ-004"];
        int e5Id = fixture.EquipmentIds["EQ-005"];
        var expectedBorrowings = new[]
        {
            (Id: fixture.BorrowingIds[$"{s1Id}:{e1Id}"], StudentId: s1Id, EquipmentId: e1Id,
                Borrowed: Lab6ApiFixture.D.AddDays(-9), Due: Lab6ApiFixture.D.AddDays(-1),
                Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active),
            (Id: fixture.BorrowingIds[$"{s1Id}:{e3Id}"], StudentId: s1Id, EquipmentId: e3Id,
                Borrowed: Lab6ApiFixture.D.AddDays(-8), Due: Lab6ApiFixture.D.AddDays(2),
                Returned: (DateOnly?)Lab6ApiFixture.D.AddDays(-2), Status: EquipmentBorrowing.Domain.BorrowingStatus.Returned),
            (Id: fixture.BorrowingIds[$"{s3Id}:{e4Id}"], StudentId: s3Id, EquipmentId: e4Id,
                Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2),
                Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active),
            (Id: fixture.BorrowingIds[$"{s3Id}:{e5Id}"], StudentId: s3Id, EquipmentId: e5Id,
                Borrowed: Lab6ApiFixture.D.AddDays(-7), Due: Lab6ApiFixture.D.AddDays(2),
                Returned: (DateOnly?)null, Status: EquipmentBorrowing.Domain.BorrowingStatus.Active)
        }.OrderBy(x => x.Id).ToArray();
        var persistedBorrowingEntities = await freshDb.Borrowings.AsNoTracking()
            .OrderBy(x => x.Id)
            .ToListAsync();
        var persistedBorrowings = persistedBorrowingEntities
            .Select(x => (Id: x.Id, StudentId: x.StudentId, EquipmentId: x.EquipmentId,
                Borrowed: x.DateBorrowed, Due: x.ExpectedReturnDate,
                Returned: x.DateReturned, Status: x.Status))
            .ToArray();
        Assert.Equal(expectedBorrowings, persistedBorrowings);

        var persistedE2 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id);
        var persistedE1 = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e1Id);
        Assert.True(persistedE2.IsAvailable);
        Assert.False(persistedE1.IsAvailable);
    }

    [Fact]
    public async Task TC6_E04_PostgreSqlRollback()
    {
        await fixture.ResetAsync();

        int s4Id = fixture.StudentIds["ST-400"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int e6Id = fixture.EquipmentIds["EQ-006"];
        var previousInjection = Environment.GetEnvironmentVariable(
            "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT");

        (int Id, int StudentId, int EquipmentId, DateOnly Borrowed, DateOnly Due,
            DateOnly? Returned, EquipmentBorrowing.Domain.BorrowingStatus Status)[] baselineBorrowings;
        (int Id, string Code, string Name, bool IsAvailable)[] baselineEquipment;

        await using (var baselineDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var rows = await baselineDb.Borrowings.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            baselineBorrowings = rows.Select(x => (x.Id, x.StudentId, x.EquipmentId,
                x.DateBorrowed, x.ExpectedReturnDate, x.DateReturned, x.Status)).ToArray();
            var equipment = await baselineDb.Equipment.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
            baselineEquipment = equipment.Select(x => (x.Id, x.AssetTag, x.Name, x.IsAvailable)).ToArray();
        }

        HttpResponseMessage failedResponse;
        try
        {
            Environment.SetEnvironmentVariable(
                "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT",
                "true");

            failedResponse = await fixture.Client.PostAsJsonAsync(
                "/api/v1/checkout-requests",
                new CreateCheckoutRequest
                {
                    StudentId = s4Id,
                    EquipmentIds = new List<int> { e2Id, e6Id },
                    ExpectedReturnDate = Lab6ApiFixture.D.AddDays(2)
                });
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT",
                previousInjection);
        }

        Assert.Equal(HttpStatusCode.InternalServerError, failedResponse.StatusCode);
        var errorBody = await failedResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", errorBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", errorBody, StringComparison.OrdinalIgnoreCase);
        var safeError = await failedResponse.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(safeError);
        Assert.Equal("server_error", safeError.Code);
        Assert.Equal("An unexpected server error occurred.", safeError.Message);

        // This new context opens a separate PostgreSQL connection after the request
        // transaction and its DbContext have been disposed.
        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBorrowingEntities = await freshDb.Borrowings.AsNoTracking()
            .OrderBy(x => x.Id)
            .ToListAsync();
        var persistedBorrowings = persistedBorrowingEntities.Select(x => (x.Id, x.StudentId,
            x.EquipmentId, x.DateBorrowed, x.ExpectedReturnDate, x.DateReturned, x.Status)).ToArray();
        Assert.Equal(baselineBorrowings, persistedBorrowings);

        var persistedEquipmentEntities = await freshDb.Equipment.AsNoTracking()
            .OrderBy(x => x.Id)
            .ToListAsync();
        var persistedEquipment = persistedEquipmentEntities
            .Select(x => (x.Id, x.AssetTag, x.Name, x.IsAvailable))
            .ToArray();
        Assert.Equal(baselineEquipment, persistedEquipment);
        Assert.Empty(await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == s4Id &&
                (x.EquipmentId == e2Id || x.EquipmentId == e6Id))
            .ToListAsync());
        Assert.True((await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id)).IsAvailable);
        Assert.True((await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e6Id)).IsAvailable);
    }

    [Fact]
    public async Task TC6_E05_StaleAndConflictingState()
    {
        await fixture.ResetAsync();

        int s4Id = fixture.StudentIds["ST-400"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int e6Id = fixture.EquipmentIds["EQ-006"];
        var dueDate = Lab6ApiFixture.D.AddDays(2);

        // Observe E2 as available from the reset fixture, then issue it through the API.
        var equipmentResponse = await fixture.Client.GetAsync($"/api/v1/equipment/{e2Id}");
        Assert.Equal(HttpStatusCode.OK, equipmentResponse.StatusCode);
        var availableE2 = await equipmentResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(availableE2);
        Assert.True(availableE2.IsAvailable);

        var firstCheckoutResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = s4Id,
                EquipmentId = e2Id,
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Created, firstCheckoutResponse.StatusCode);
        var firstBorrowing = await firstCheckoutResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(firstBorrowing);
        Assert.True(firstBorrowing.Id > 0);
        Assert.Equal(s4Id, firstBorrowing.StudentId);
        Assert.Equal(e2Id, firstBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, firstBorrowing.BorrowedDate);
        Assert.Equal(dueDate, firstBorrowing.ExpectedReturnDate);
        Assert.Equal("Active", firstBorrowing.Status);
        Assert.Null(firstBorrowing.ReturnedDate);

        // This request is based on stale availability and includes E6 to detect partial writes.
        var staleCheckoutResponse = await fixture.Client.PostAsJsonAsync(
            "/api/v1/checkout-requests",
            new CreateCheckoutRequest
            {
                StudentId = s4Id,
                EquipmentIds = new List<int> { e2Id, e6Id },
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Conflict, staleCheckoutResponse.StatusCode);
        var staleError = await staleCheckoutResponse.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(staleError);
        Assert.Equal("conflict", staleError.Code);

        // Bypass the API and prove PostgreSQL rejects a second active row for E2.
        await using (var directDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            directDb.Borrowings.Add(new EquipmentBorrowing.Domain.Borrowing(
                0, s4Id, e2Id, Lab6ApiFixture.D, dueDate));
            var rejectedInsert = await Assert.ThrowsAsync<DbUpdateException>(
                () => directDb.SaveChangesAsync());
            var postgresError = Assert.IsType<Npgsql.PostgresException>(rejectedInsert.InnerException);
            Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, postgresError.SqlState);
            Assert.Equal("UX_Borrowings_OneActivePerEquipment", postgresError.ConstraintName);
        }

        // Read the committed state over a separate connection after the failed direct insert.
        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(5, await freshDb.Borrowings.CountAsync());
        var activeE2 = await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.EquipmentId == e2Id &&
                x.Status == EquipmentBorrowing.Domain.BorrowingStatus.Active)
            .ToListAsync();
        var onlyActiveE2 = Assert.Single(activeE2);
        Assert.Equal(firstBorrowing.Id, onlyActiveE2.Id);
        Assert.Equal(s4Id, onlyActiveE2.StudentId);

        Assert.Empty(await freshDb.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == s4Id && x.EquipmentId == e6Id)
            .ToListAsync());
        Assert.False((await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e2Id)).IsAvailable);
        Assert.True((await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e6Id)).IsAvailable);
    }

    [Fact]
    public async Task TC6_E06_OptionalAndProtectedFields()
    {
        await fixture.ResetAsync();

        int s1Id = fixture.StudentIds["ST-100"];
        int s2Id = fixture.StudentIds["ST-200"];
        int e1Id = fixture.EquipmentIds["EQ-001"];
        int e2Id = fixture.EquipmentIds["EQ-002"];

        // Seed non-null optional values through HTTP so the test proves they can be cleared.
        var setStudentContact = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{s1Id}",
            new UpdateStudentRequest
            {
                StudentNumber = "ST-100",
                FullName = "Ada",
                Contact = "ada.before@example.edu"
            });
        Assert.Equal(HttpStatusCode.OK, setStudentContact.StatusCode);

        var setEquipmentDescription = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e1Id}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = "EQ-001",
                Name = "Camera",
                Description = "Camera description before clearing"
            });
        Assert.Equal(HttpStatusCode.OK, setEquipmentDescription.StatusCode);

        var clearStudentContact = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{s1Id}",
            new UpdateStudentRequest
            {
                StudentNumber = "ST-100",
                FullName = "Ada",
                Contact = null
            });
        Assert.Equal(HttpStatusCode.OK, clearStudentContact.StatusCode);
        var clearedStudent = await clearStudentContact.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(clearedStudent);
        Assert.Null(clearedStudent.Contact);

        var clearEquipmentDescription = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e1Id}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = "EQ-001",
                Name = "Camera",
                Description = null
            });
        Assert.Equal(HttpStatusCode.OK, clearEquipmentDescription.StatusCode);
        var clearedEquipment = await clearEquipmentDescription.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(clearedEquipment);
        Assert.Null(clearedEquipment.Description);
        Assert.False(clearedEquipment.IsAvailable);

        var blankStudentRequired = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{s1Id}",
            new UpdateStudentRequest
            {
                StudentNumber = "ST-100",
                FullName = " ",
                Contact = null
            });
        Assert.Equal(HttpStatusCode.BadRequest, blankStudentRequired.StatusCode);
        Assert.Equal("validation_error",
            (await blankStudentRequired.Content.ReadFromJsonAsync<ApiError>())?.Code);

        var blankEquipmentRequired = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e1Id}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = "EQ-001",
                Name = " ",
                Description = null
            });
        Assert.Equal(HttpStatusCode.BadRequest, blankEquipmentRequired.StatusCode);
        Assert.Equal("validation_error",
            (await blankEquipmentRequired.Content.ReadFromJsonAsync<ApiError>())?.Code);

        var duplicateStudent = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/students/{s1Id}",
            new UpdateStudentRequest
            {
                StudentNumber = "ST-200",
                FullName = "Ada",
                Contact = null
            });
        Assert.Equal(HttpStatusCode.Conflict, duplicateStudent.StatusCode);
        Assert.Equal("duplicate", (await duplicateStudent.Content.ReadFromJsonAsync<ApiError>())?.Code);

        var duplicateEquipment = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e1Id}",
            new UpdateEquipmentRequest
            {
                EquipmentCode = "EQ-002",
                Name = "Camera",
                Description = null
            });
        Assert.Equal(HttpStatusCode.Conflict, duplicateEquipment.StatusCode);
        Assert.Equal("duplicate", (await duplicateEquipment.Content.ReadFromJsonAsync<ApiError>())?.Code);

        var protectedAvailability = await fixture.Client.PutAsJsonAsync(
            $"/api/v1/equipment/{e1Id}",
            new
            {
                EquipmentCode = "EQ-001",
                Name = "Camera",
                Description = (string?)null,
                IsAvailable = true
            });
        Assert.Equal(HttpStatusCode.BadRequest, protectedAvailability.StatusCode);
        Assert.Equal("validation_error",
            (await protectedAvailability.Content.ReadFromJsonAsync<ApiError>())?.Code);

        await using var freshDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(4, await freshDb.Students.CountAsync());
        Assert.Equal(7, await freshDb.Equipment.CountAsync());
        Assert.Equal(4, await freshDb.Borrowings.CountAsync());

        var persistedStudent = await freshDb.Students.AsNoTracking().SingleAsync(x => x.Id == s1Id);
        Assert.Equal("ST-100", persistedStudent.StudentNumber);
        Assert.Equal("Ada", persistedStudent.FullName);
        Assert.Null(persistedStudent.ContactInformation);
        Assert.True(persistedStudent.IsAllowedToBorrow);
        Assert.Equal(1, await freshDb.Students.CountAsync(x => x.StudentNumber == "ST-100"));
        Assert.Equal("ST-200", (await freshDb.Students.AsNoTracking()
            .SingleAsync(x => x.Id == s2Id)).StudentNumber);

        var persistedEquipment = await freshDb.Equipment.AsNoTracking().SingleAsync(x => x.Id == e1Id);
        Assert.Equal("EQ-001", persistedEquipment.AssetTag);
        Assert.Equal("Camera", persistedEquipment.Name);
        Assert.Null(persistedEquipment.Description);
        Assert.False(persistedEquipment.IsAvailable);
        Assert.Equal(1, await freshDb.Equipment.CountAsync(x => x.AssetTag == "EQ-001"));
        Assert.Equal("EQ-002", (await freshDb.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == e2Id)).AssetTag);

        var activeE1 = await freshDb.Borrowings.AsNoTracking()
            .SingleAsync(x => x.Id == fixture.BorrowingIds[$"{s1Id}:{e1Id}"]);
        Assert.Equal(s1Id, activeE1.StudentId);
        Assert.Equal(e1Id, activeE1.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-9), activeE1.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-1), activeE1.ExpectedReturnDate);
        Assert.Null(activeE1.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, activeE1.Status);

        int e3Id = fixture.EquipmentIds["EQ-003"];
        var returnedE3 = await freshDb.Borrowings.AsNoTracking()
            .SingleAsync(x => x.Id == fixture.BorrowingIds[$"{s1Id}:{e3Id}"]);
        Assert.Equal(s1Id, returnedE3.StudentId);
        Assert.Equal(e3Id, returnedE3.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-8), returnedE3.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D.AddDays(2), returnedE3.ExpectedReturnDate);
        Assert.Equal(Lab6ApiFixture.D.AddDays(-2), returnedE3.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Returned, returnedE3.Status);
    }

    [Fact]
    public async Task TC6_E07_TransportAndUncertainOutcome()
    {
        await fixture.ResetAsync();

        // E07a: simulate an unreachable API with no HTTP response and prove there is no retry.
        using (var unreachableHandler = new UnreachableApiHandler())
        using (var unreachableHttp = new HttpClient(unreachableHandler)
        {
            BaseAddress = new Uri("http://equipment-borrowing.test/")
        })
        {
            var unreachableClient = new BorrowingApiClient(unreachableHttp);
            var transportFailure = await Assert.ThrowsAsync<HttpRequestException>(() =>
                unreachableClient.BorrowMultipleAsync(
                    fixture.StudentIds["ST-400"],
                    new[] { fixture.EquipmentIds["EQ-002"], fixture.EquipmentIds["EQ-006"] },
                    Lab6ApiFixture.D.AddDays(2)));

            Assert.Null(transportFailure.StatusCode);
            Assert.Contains("unknown", transportFailure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no HTTP response", transportFailure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, unreachableHandler.RequestCount);
        }

        // E07b: a reachable API fault returns a safe HTTP 500 to the desktop API client.
        await fixture.ResetAsync();
        int s4Id = fixture.StudentIds["ST-400"];
        int e2Id = fixture.EquipmentIds["EQ-002"];
        int e6Id = fixture.EquipmentIds["EQ-006"];
        var previousInjection = Environment.GetEnvironmentVariable(
            "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT");
        try
        {
            Environment.SetEnvironmentVariable(
                "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT",
                "true");
            var serverFailure = await Assert.ThrowsAsync<HttpRequestException>(() =>
                new BorrowingApiClient(fixture.Client).BorrowMultipleAsync(
                    s4Id,
                    new[] { e2Id, e6Id },
                    Lab6ApiFixture.D.AddDays(2)));

            Assert.Equal(HttpStatusCode.InternalServerError, serverFailure.StatusCode);
            Assert.Equal("An unexpected server error occurred.", serverFailure.Message);
            Assert.DoesNotContain("Exception", serverFailure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("StackTrace", serverFailure.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "EQUIPMENT_BORROWING_TEST_THROW_AFTER_FIRST_INSERT",
                previousInjection);
        }

        await using (var afterServerFault = await fixture.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(4, await afterServerFault.Borrowings.CountAsync());
            Assert.True((await afterServerFault.Equipment.AsNoTracking()
                .SingleAsync(x => x.Id == e2Id)).IsAvailable);
            Assert.True((await afterServerFault.Equipment.AsNoTracking()
                .SingleAsync(x => x.Id == e6Id)).IsAvailable);
        }

        // E07c: forward to the real API, then drop its successful response to simulate
        // losing the commit acknowledgement after PostgreSQL has committed the request.
        await fixture.ResetAsync();
        s4Id = fixture.StudentIds["ST-400"];
        e2Id = fixture.EquipmentIds["EQ-002"];
        e6Id = fixture.EquipmentIds["EQ-006"];
        using (var droppedAckHandler = new LostCheckoutAcknowledgementHandler(fixture.Client))
        using (var desktopHttp = new HttpClient(droppedAckHandler)
        {
            BaseAddress = fixture.Client.BaseAddress
        })
        {
            var desktopClient = new BorrowingApiClient(desktopHttp);
            var unknownOutcome = await Assert.ThrowsAsync<HttpRequestException>(() =>
                desktopClient.BorrowAsync(s4Id, e2Id, Lab6ApiFixture.D.AddDays(2)));

            Assert.Equal(1, droppedAckHandler.RequestCount);
            Assert.Equal(HttpMethod.Post, droppedAckHandler.ForwardedMethod);
            Assert.Equal("/api/v1/borrowings", droppedAckHandler.ForwardedPath);
            using var forwardedBody = System.Text.Json.JsonDocument.Parse(
                droppedAckHandler.ForwardedContent!);
            Assert.Equal(s4Id, forwardedBody.RootElement.GetProperty("studentId").GetInt32());
            Assert.Equal(e2Id, forwardedBody.RootElement.GetProperty("equipmentId").GetInt32());
            Assert.Equal(Lab6ApiFixture.D.AddDays(2).ToString("yyyy-MM-dd"),
                forwardedBody.RootElement.GetProperty("expectedReturnDate").GetString());
            Assert.Equal(HttpStatusCode.Created, droppedAckHandler.ApiResponseStatusCode);
            Assert.True(droppedAckHandler.ResponseDiscarded);
            Assert.Null(unknownOutcome.StatusCode);
            Assert.Contains("unknown", unknownOutcome.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no HTTP response", unknownOutcome.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("refresh", unknownOutcome.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("before deciding whether to retry", unknownOutcome.Message,
                StringComparison.OrdinalIgnoreCase);
        }

        // Inspect the outcome independently before any further client operation.
        await using var afterLostAcknowledgement = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(5, await afterLostAcknowledgement.Borrowings.CountAsync());
        var committedS4E2 = await afterLostAcknowledgement.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == s4Id && x.EquipmentId == e2Id)
            .ToListAsync();
        var committedBorrowing = Assert.Single(committedS4E2);
        Assert.True(committedBorrowing.Id > 0);
        Assert.Equal(Lab6ApiFixture.D, committedBorrowing.DateBorrowed);
        Assert.Equal(Lab6ApiFixture.D.AddDays(2), committedBorrowing.ExpectedReturnDate);
        Assert.Null(committedBorrowing.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, committedBorrowing.Status);
        Assert.Empty(await afterLostAcknowledgement.Borrowings.AsNoTracking()
            .Where(x => x.StudentId == s4Id && x.EquipmentId == e6Id)
            .ToListAsync());
        Assert.False((await afterLostAcknowledgement.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == e2Id)).IsAvailable);
        Assert.True((await afterLostAcknowledgement.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == e6Id)).IsAvailable);
    }

    [Fact]
    public async Task TC6_E08_FreshConnectionsAndApiRestart()
    {
        await fixture.ResetAsync();

        string connectionString = Environment.GetEnvironmentVariable(
            "EQUIPMENT_BORROWING_TEST_CONNECTION_STRING")!;
        int port = GetAvailablePort();
        var address = new Uri($"http://127.0.0.1:{port}/");
        string apiDll = GetApiAssemblyPath();

        await using var firstApi = await RunningLab6Api.StartAsync(
            apiDll, address, connectionString, Lab6ApiFixture.D);

        var createStudentResponse = await firstApi.Client.PostAsJsonAsync(
            "/api/v1/students",
            new CreateStudentRequest
            {
                StudentNumber = "ST-500",
                FullName = "Eve Lab6",
                Contact = "eve.lab6@example.edu"
            });
        Assert.Equal(HttpStatusCode.Created, createStudentResponse.StatusCode);
        var createdStudent = await createStudentResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(createdStudent);
        Assert.True(createdStudent.Id > 0);
        Assert.Equal("ST-500", createdStudent.StudentNumber);
        Assert.Equal("Eve Lab6", createdStudent.FullName);
        Assert.Equal("eve.lab6@example.edu", createdStudent.Contact);
        Assert.True(createdStudent.IsEligible);

        var createEquipmentResponse = await firstApi.Client.PostAsJsonAsync(
            "/api/v1/equipment",
            new CreateEquipmentRequest
            {
                EquipmentCode = "EQ-008",
                Name = "Headset",
                Description = "Lab 6 process-restart equipment"
            });
        Assert.Equal(HttpStatusCode.Created, createEquipmentResponse.StatusCode);
        var createdEquipment = await createEquipmentResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(createdEquipment);
        Assert.True(createdEquipment.Id > 0);
        Assert.Equal("EQ-008", createdEquipment.EquipmentCode);
        Assert.Equal("Headset", createdEquipment.Name);
        Assert.Equal("Lab 6 process-restart equipment", createdEquipment.Description);
        Assert.True(createdEquipment.IsAvailable);

        var dueDate = Lab6ApiFixture.D.AddDays(2);
        var createBorrowingResponse = await firstApi.Client.PostAsJsonAsync(
            "/api/v1/borrowings",
            new CreateBorrowingRequest
            {
                StudentId = createdStudent.Id,
                EquipmentId = createdEquipment.Id,
                ExpectedReturnDate = dueDate
            });
        Assert.Equal(HttpStatusCode.Created, createBorrowingResponse.StatusCode);
        var createdBorrowing = await createBorrowingResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(createdBorrowing);
        Assert.True(createdBorrowing.Id > 0);
        Assert.Equal(createdStudent.Id, createdBorrowing.StudentId);
        Assert.Equal(createdEquipment.Id, createdBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, createdBorrowing.BorrowedDate);
        Assert.Equal(dueDate, createdBorrowing.ExpectedReturnDate);
        Assert.Null(createdBorrowing.ReturnedDate);
        Assert.Equal("Active", createdBorrowing.Status);

        await using (var afterCheckoutDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(5, await afterCheckoutDb.Students.CountAsync());
            Assert.Equal(8, await afterCheckoutDb.Equipment.CountAsync());
            Assert.Equal(5, await afterCheckoutDb.Borrowings.CountAsync());
            var persistedStudent = await afterCheckoutDb.Students.AsNoTracking()
                .SingleAsync(x => x.Id == createdStudent.Id);
            Assert.Equal("ST-500", persistedStudent.StudentNumber);
            Assert.Equal("Eve Lab6", persistedStudent.FullName);
            Assert.Equal("eve.lab6@example.edu", persistedStudent.ContactInformation);
            var persistedEquipment = await afterCheckoutDb.Equipment.AsNoTracking()
                .SingleAsync(x => x.Id == createdEquipment.Id);
            Assert.Equal("EQ-008", persistedEquipment.AssetTag);
            Assert.Equal("Headset", persistedEquipment.Name);
            Assert.False(persistedEquipment.IsAvailable);
            var persistedBorrowing = await afterCheckoutDb.Borrowings.AsNoTracking()
                .SingleAsync(x => x.Id == createdBorrowing.Id);
            Assert.Equal(createdStudent.Id, persistedBorrowing.StudentId);
            Assert.Equal(createdEquipment.Id, persistedBorrowing.EquipmentId);
            Assert.Equal(Lab6ApiFixture.D, persistedBorrowing.DateBorrowed);
            Assert.Equal(dueDate, persistedBorrowing.ExpectedReturnDate);
            Assert.Null(persistedBorrowing.DateReturned);
            Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Active, persistedBorrowing.Status);
        }

        var returnResponse = await firstApi.Client.PostAsJsonAsync(
            $"/api/v1/borrowings/{createdBorrowing.Id}/return",
            new EmptyJsonObject());
        Assert.Equal(HttpStatusCode.OK, returnResponse.StatusCode);
        var returnedBorrowing = await returnResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(returnedBorrowing);
        Assert.Equal(createdBorrowing.Id, returnedBorrowing.Id);
        Assert.Equal(createdStudent.Id, returnedBorrowing.StudentId);
        Assert.Equal(createdEquipment.Id, returnedBorrowing.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, returnedBorrowing.ReturnedDate);
        Assert.Equal("Returned", returnedBorrowing.Status);

        await using (var afterReturnDb = await fixture.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(5, await afterReturnDb.Borrowings.CountAsync());
            var persistedBorrowing = await afterReturnDb.Borrowings.AsNoTracking()
                .SingleAsync(x => x.Id == createdBorrowing.Id);
            Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Returned, persistedBorrowing.Status);
            Assert.Equal(Lab6ApiFixture.D, persistedBorrowing.DateReturned);
            Assert.Equal(createdStudent.Id, persistedBorrowing.StudentId);
            Assert.Equal(createdEquipment.Id, persistedBorrowing.EquipmentId);
            Assert.True((await afterReturnDb.Equipment.AsNoTracking()
                .SingleAsync(x => x.Id == createdEquipment.Id)).IsAvailable);
        }

        await firstApi.StopAsync();

        // Start a new API process on the same address and retrieve the persisted records.
        await using var restartedApi = await RunningLab6Api.StartAsync(
            apiDll, address, connectionString, Lab6ApiFixture.D);
        var studentAfterRestartResponse = await restartedApi.Client.GetAsync(
            $"/api/v1/students/{createdStudent.Id}");
        Assert.Equal(HttpStatusCode.OK, studentAfterRestartResponse.StatusCode);
        var studentAfterRestart = await studentAfterRestartResponse.Content.ReadFromJsonAsync<StudentResponse>();
        Assert.NotNull(studentAfterRestart);
        Assert.Equal(createdStudent.Id, studentAfterRestart.Id);
        Assert.Equal("ST-500", studentAfterRestart.StudentNumber);
        Assert.Equal("Eve Lab6", studentAfterRestart.FullName);

        var equipmentAfterRestartResponse = await restartedApi.Client.GetAsync(
            $"/api/v1/equipment/{createdEquipment.Id}");
        Assert.Equal(HttpStatusCode.OK, equipmentAfterRestartResponse.StatusCode);
        var equipmentAfterRestart = await equipmentAfterRestartResponse.Content.ReadFromJsonAsync<EquipmentResponse>();
        Assert.NotNull(equipmentAfterRestart);
        Assert.Equal(createdEquipment.Id, equipmentAfterRestart.Id);
        Assert.Equal("EQ-008", equipmentAfterRestart.EquipmentCode);
        Assert.True(equipmentAfterRestart.IsAvailable);

        var borrowingAfterRestartResponse = await restartedApi.Client.GetAsync(
            $"/api/v1/borrowings/{createdBorrowing.Id}");
        Assert.Equal(HttpStatusCode.OK, borrowingAfterRestartResponse.StatusCode);
        var borrowingAfterRestart = await borrowingAfterRestartResponse.Content.ReadFromJsonAsync<BorrowingResponse>();
        Assert.NotNull(borrowingAfterRestart);
        Assert.Equal(createdBorrowing.Id, borrowingAfterRestart.Id);
        Assert.Equal(createdStudent.Id, borrowingAfterRestart.StudentId);
        Assert.Equal(createdEquipment.Id, borrowingAfterRestart.EquipmentId);
        Assert.Equal(Lab6ApiFixture.D, borrowingAfterRestart.BorrowedDate);
        Assert.Equal(dueDate, borrowingAfterRestart.ExpectedReturnDate);
        Assert.Equal(Lab6ApiFixture.D, borrowingAfterRestart.ReturnedDate);
        Assert.Equal("Returned", borrowingAfterRestart.Status);

        var studentHistoryResponse = await restartedApi.Client.GetAsync(
            $"/api/v1/students/{createdStudent.Id}/borrowings");
        Assert.Equal(HttpStatusCode.OK, studentHistoryResponse.StatusCode);
        var studentHistory = await studentHistoryResponse.Content.ReadFromJsonAsync<BorrowingResponse[]>();
        Assert.NotNull(studentHistory);
        Assert.Equal(createdBorrowing.Id, Assert.Single(studentHistory).Id);

        await using var afterRestartDb = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(5, await afterRestartDb.Students.CountAsync());
        Assert.Equal(8, await afterRestartDb.Equipment.CountAsync());
        Assert.Equal(5, await afterRestartDb.Borrowings.CountAsync());
        var finalStudent = await afterRestartDb.Students.AsNoTracking()
            .SingleAsync(x => x.Id == createdStudent.Id);
        var finalEquipment = await afterRestartDb.Equipment.AsNoTracking()
            .SingleAsync(x => x.Id == createdEquipment.Id);
        var finalBorrowing = await afterRestartDb.Borrowings.AsNoTracking()
            .SingleAsync(x => x.Id == createdBorrowing.Id);
        Assert.Equal(studentAfterRestart.Id, finalStudent.Id);
        Assert.Equal(studentAfterRestart.StudentNumber, finalStudent.StudentNumber);
        Assert.Equal(equipmentAfterRestart.EquipmentCode, finalEquipment.AssetTag);
        Assert.Equal(equipmentAfterRestart.IsAvailable, finalEquipment.IsAvailable);
        Assert.Equal(borrowingAfterRestart.Id, finalBorrowing.Id);
        Assert.Equal(borrowingAfterRestart.StudentId, finalBorrowing.StudentId);
        Assert.Equal(borrowingAfterRestart.EquipmentId, finalBorrowing.EquipmentId);
        Assert.Equal(borrowingAfterRestart.ReturnedDate, finalBorrowing.DateReturned);
        Assert.Equal(EquipmentBorrowing.Domain.BorrowingStatus.Returned, finalBorrowing.Status);
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string GetApiAssemblyPath()
    {
        string repositoryRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string configuration = new DirectoryInfo(
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        string targetFramework = new DirectoryInfo(
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
        return Path.Combine(repositoryRoot, "src", "EquipmentBorrowing.Api", "bin",
            configuration, targetFramework, "EquipmentBorrowing.Api.dll");
    }

    private sealed class RunningLab6Api(Process process, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public static async Task<RunningLab6Api> StartAsync(
            string apiDll,
            Uri address,
            string connectionString,
            DateOnly fixedDate)
        {
            Assert.True(File.Exists(apiDll), $"API assembly was not found: {apiDll}");
            var startInfo = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(apiDll)!
            };
            startInfo.ArgumentList.Add(apiDll);
            startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Lab6Test";
            startInfo.Environment["DOTNET_ENVIRONMENT"] = "Lab6Test";
            startInfo.Environment["ASPNETCORE_URLS"] = address.GetLeftPart(UriPartial.Authority);
            startInfo.Environment["EQUIPMENT_BORROWING_CONNECTION_STRING"] = connectionString;
            startInfo.Environment["EQUIPMENT_BORROWING_TEST_DATE"] = fixedDate.ToString("yyyy-MM-dd");

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("The Lab 6 API process did not start.");
            var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(30) };
            var runningApi = new RunningLab6Api(process, client);
            var diagnosticLock = new object();
            var standardOutput = new StringBuilder();
            var standardError = new StringBuilder();

            void AppendDiagnostic(StringBuilder buffer, string? line)
            {
                if (line is null)
                    return;

                lock (diagnosticLock)
                {
                    buffer.AppendLine(line);
                    if (buffer.Length > 8_000)
                        buffer.Remove(0, buffer.Length - 8_000);
                }
            }

            string GetStartupDiagnostics()
            {
                lock (diagnosticLock)
                    return $"stdout:\n{standardOutput}\nstderr:\n{standardError}";
            }

            process.OutputDataReceived += (_, args) => AppendDiagnostic(standardOutput, args.Data);
            process.ErrorDataReceived += (_, args) => AppendDiagnostic(standardError, args.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                using var readinessClient = new HttpClient
                {
                    BaseAddress = address,
                    Timeout = TimeSpan.FromSeconds(1)
                };
                var startupDeadline = TimeSpan.FromSeconds(30);
                var startupTimer = Stopwatch.StartNew();

                while (startupTimer.Elapsed < startupDeadline)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException(
                            $"The Lab 6 API process exited during startup with code {process.ExitCode}. " +
                            GetStartupDiagnostics());

                    try
                    {
                        using var response = await readinessClient.GetAsync("/api/v1/equipment");
                        if (response.StatusCode == HttpStatusCode.OK)
                            return runningApi;
                    }
                    catch (HttpRequestException)
                    {
                        // Kestrel has not started listening yet.
                    }
                    catch (TaskCanceledException)
                    {
                        // A readiness request can time out while the API is initializing.
                    }

                    var remaining = startupDeadline - startupTimer.Elapsed;
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay(remaining < TimeSpan.FromMilliseconds(100)
                            ? remaining
                            : TimeSpan.FromMilliseconds(100));
                }

                var exitDetails = process.HasExited
                    ? $" The process exited with code {process.ExitCode}."
                    : string.Empty;
                throw new TimeoutException(
                    $"The Lab 6 API did not become ready within {startupDeadline}.{exitDetails} " +
                    GetStartupDiagnostics());
            }
            catch
            {
                await runningApi.DisposeAsync();
                throw;
            }
        }

        public async Task StopAsync()
        {
            Client.Dispose();
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            process.Dispose();
        }
    }

    private sealed class UnreachableApiHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            throw new HttpRequestException("Connection refused; no API response was received.");
        }
    }

    private sealed class LostCheckoutAcknowledgementHandler(HttpClient apiClient) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public HttpMethod? ForwardedMethod { get; private set; }
        public string? ForwardedPath { get; private set; }
        public string? ForwardedContent { get; private set; }
        public HttpStatusCode? ApiResponseStatusCode { get; private set; }
        public bool ResponseDiscarded { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            using var forwardedRequest = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
                forwardedRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);

            if (request.Content is not null)
            {
                var content = new ByteArrayContent(
                    await request.Content.ReadAsByteArrayAsync(cancellationToken));
                ForwardedContent = await request.Content.ReadAsStringAsync(cancellationToken);
                foreach (var header in request.Content.Headers)
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                forwardedRequest.Content = content;
            }

            ForwardedMethod = forwardedRequest.Method;
            ForwardedPath = forwardedRequest.RequestUri?.AbsolutePath;
            var response = await apiClient.SendAsync(forwardedRequest, cancellationToken);
            try
            {
                // Keep the server's real response status for the test, then discard
                // the response before it can reach the borrowing client.
                ApiResponseStatusCode = response.StatusCode;
                ResponseDiscarded = true;
            }
            finally
            {
                response.Dispose();
            }

            throw new HttpRequestException(
                "The connection dropped before the checkout acknowledgement reached the client.");
        }
    }
}
