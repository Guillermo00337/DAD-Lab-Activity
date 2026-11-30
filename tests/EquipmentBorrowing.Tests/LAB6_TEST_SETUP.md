# Lab 6 test foundation

The Lab 6 harness uses `WebApplicationFactory<Program>` so API tests exercise ASP.NET routing, model binding, filters and response serialization. Database and persistence assertions use PostgreSQL through fresh EF Core contexts; SQLite and EF Core InMemory are not used as PostgreSQL evidence.

## Disposable database

Create a disposable PostgreSQL database named `equipment_borrowing_test`, then set `EQUIPMENT_BORROWING_TEST_CONNECTION_STRING` to its connection string. The harness refuses any other database name. Do not point it at the application or a shared/production database: each scenario reset deletes all rows from the three application tables and reseeds deterministic data.

The fixture fixes local date `D` to **2026-11-30** and replaces the API's `TimeProvider` with that date. Seeds are S1–S4 (`ST-100` through `ST-400`) and E1–E7 (`EQ-001` through `EQ-007`). Fixture IDs are resolved after insert and exposed by business identifier; tests must not hard-code generated PostgreSQL IDs. Each scenario must call `Lab6ApiFixture.ResetAsync()` before arranging its own changes. The Lab 6 API test collection is non-parallel because its scenarios share this disposable database.

## Run

From the repository root:

```powershell
$env:EQUIPMENT_BORROWING_TEST_CONNECTION_STRING = "Host=localhost;Database=equipment_borrowing_test;Username=...;Password=..."
dotnet test tests/EquipmentBorrowing.Tests/EquipmentBorrowing.Tests.csproj
```

The Lab 6 automated cases are implemented in `Lab6FoundationTests.cs`. Following the E08 test-client timeout correction, the targeted E08 test passed 1/1 and the full suite passed 46/46 after removal of the temporary development delay middleware. Both manual acceptance checks are recorded in [`docs/ACTIVITY_6_MANUAL_ACCEPTANCE.md`](../../docs/ACTIVITY_6_MANUAL_ACCEPTANCE.md); test and acceptance traceability is in [`docs/ACTIVITY_6_TRACEABILITY_AND_VERIFICATION.md`](../../docs/ACTIVITY_6_TRACEABILITY_AND_VERIFICATION.md).
