# Activity 6 Traceability and Verification Record

Branch: `activity-6`. Lab 6 tag at this audit: `lab6-submitted`. Revision: `084eb56895b26ff5b8f0938376ec0886fa552142`. Fixed API test date: `D = 2026-11-30`.

At this audit, local `HEAD`, local tag `lab6-submitted`, and cached remote-tracking ref `origin/activity-6` all resolved to the revision above. A live `git ls-remote` check was attempted but could not resolve `github.com`; therefore the live remote refs could not be independently confirmed in this audit. The Lab 5 tag `lab5-submitted` remains at `349f02645373b45b58ca99a3d68037db1c0e5c5b`.

## Automated case coverage

The Lab 6 template defines 22 automated cases: U01–U09, U12–U16, and E01–E08. Each named case below is implemented as a separate `[Fact]` in [`Lab6FoundationTests.cs`](../tests/EquipmentBorrowing.Tests/Lab6FoundationTests.cs). The fixture, controlled date, database requirements, and run command are documented in [`LAB6_TEST_SETUP.md`](../tests/EquipmentBorrowing.Tests/LAB6_TEST_SETUP.md).

| Lab 6 use case / objective | Automated coverage |
|---|---|
| UC-01 Catalog | TC6-U01, TC6-E07 |
| UC-02 Available equipment | TC6-U02 |
| UC-03 Borrow equipment | TC6-U03, TC6-E02, TC6-E03, TC6-E05, TC6-E07, TC6-E08 |
| UC-04 Active borrowings | TC6-U04, TC6-U09 |
| UC-05 Return equipment | TC6-U05, TC6-U14, TC6-E08 |
| UC-06 Multi-item checkout | TC6-U06, TC6-E02, TC6-E03, TC6-E04, TC6-E05, TC6-E07 |
| UC-07 Student history | TC6-U07 |
| UC-08 Equipment history | TC6-U08, TC6-U16 |
| UC-09 Search and ordering | TC6-U09, TC6-E03 |
| UC-12 Register student | TC6-U12, TC6-E01, TC6-E08 |
| UC-13 Update student | TC6-U13, TC6-E01, TC6-E06 |
| UC-14 Eligibility transitions | TC6-U14 |
| UC-15 Register equipment | TC6-U15, TC6-E01, TC6-E08 |
| UC-16 Update equipment | TC6-U16, TC6-E01, TC6-E06 |

The error-case objectives are also present as individual tests: E01 normalized uniqueness, E02 borrowing-limit boundaries, E03 protocol errors, E04 PostgreSQL rollback, E05 stale/conflicting state, E06 optional/protected fields, E07 transport failure and uncertain outcome, and E08 fresh connections and API restart. This is an implementation-presence audit; it does not mark the database-backed assertions as passed.

## Manual acceptance traceability

| Case | Status | Observed result and evidence |
|---|---|---|
| MA6-01 Desktop responsiveness | Passed (manual) | With the 3000 ms development delay enabled, the app responded without freezing. The outage state and message were visible while the API was unavailable; the recorded database counts were 4 students, 7 equipment, 4 borrowings, and 3 active. After API restart the desktop showed 7 equipment records / 4 available. See the [manual checklist](ACTIVITY_6_MANUAL_ACCEPTANCE.md) and [observation record](evidence/MA6-01-observations.md), with the three MA6-01 screenshots linked there. |
| MA6-02 Independent API and synchronization | Passed (manual) | API ran without the desktop; OpenAPI listed student GET 200 and POST 201/400/409/500; independent POST created ST-500 with HTTP 201; pgAdmin showed one persisted row ID 2186; desktop displayed ST-500; desktop source/project inspection found no direct database access. See the [manual checklist](ACTIVITY_6_MANUAL_ACCEPTANCE.md) and its linked evidence files. |

These manual results are based on the observations and evidence recorded for MA6-01 and MA6-02. No screenshot is claimed for an event that is not present in the evidence index.

## Automated execution record

After removing the temporary `LAB6_HTTP_DELAY_MS` middleware from `Program.cs`, the targeted `TC6_E08_FreshConnectionsAndApiRestart` test passed (**1/1**) and the full test suite passed (**46/46**). The Lab6Test fixed-clock configuration remains.

The E08 startup failure was traced to the test helper's normal API `HttpClient` timeout of 3 seconds: the initial `POST /api/v1/students` at the then-current line 1786 could exceed that during the database round trip. The test-only client timeout was increased to 30 seconds. The separate readiness client still uses one-second probes with a bounded 30-second overall startup deadline, checks for API process exit, and retains stdout/stderr diagnostics on startup failure. E08 was rerun successfully after this correction, followed by the successful 46/46 full-suite run. No production API timeout was changed.

The test project is run with the disposable PostgreSQL connection configured as described in [`LAB6_TEST_SETUP.md`](../tests/EquipmentBorrowing.Tests/LAB6_TEST_SETUP.md). Build and `git diff --check` results from earlier verification are separate from the test results above.

## Baseline preservation

The `lab5-submitted` tag still resolves to `349f02645373b45b58ca99a3d68037db1c0e5c5b`. At audit start, the tracked working tree had no modifications; the pending Lab 6 documentation and evidence were untracked additions. No Lab 5 source, test, or documentation files were edited as part of this audit.
