# Activity 6 Manual Acceptance Checklist

This checklist translates MA6-01 and MA6-02 from the Lab 6 handout into manual acceptance records. Both checks are complete based on the recorded observations and evidence below.

## MA6-01 — Desktop responsiveness

- [x] Reset the isolated Lab 6 PostgreSQL fixture and start the API and desktop client.
- [x] Enable a 3000 ms development HTTP delay. The app responded without freezing while the delayed request was pending.
- [x] Stop the API while the desktop was running. With the API unavailable, database counts were 4 students, 7 equipment, 4 borrowings, and 3 active borrowings. The screenshot shows the message: “Unable to load the catalog from the API. Check the API connection and choose Refresh to retry.”
- [x] Restart the API and refresh the desktop. It showed 7 equipment records and 4 available.
- [x] Record the observations in [`docs/evidence/MA6-01-observations.md`](evidence/MA6-01-observations.md). This acceptance check was performed manually; no UI automation was used.

Evidence inspected:

- [`MA6-01-delayed-loading.png`](evidence/MA6-01-delayed-loading.png) — loading state during the 3000 ms delay.
- [`MA6-01-api-unavailable.png`](evidence/MA6-01-api-unavailable.png) — outage message while the API was unavailable.
- [`MA6-01-api-recovered.png`](evidence/MA6-01-api-recovered.png) — desktop after API restart, showing 7 records and 4 available.
- [`MA6-01-observations.md`](evidence/MA6-01-observations.md) — recorded observations, including database counts.

Expected result: responsive UI with a visible loading state and understandable unreachable-API handling; no unintended writes.

## MA6-02 — Independent API and synchronization

- [x] Run the API without the desktop. The API was exercised independently.
- [x] Compare the student operations in OpenAPI: GET returned/documented HTTP 200; POST listed HTTP 201, 400, 409, and 500.
- [x] POST a student with student number `ST-500` through an independent HTTP client. The observed response was HTTP 201.
- [x] Verify the independent change in pgAdmin: one persisted `ST-500` row with ID `2186`.
- [x] Refresh the desktop and verify it displays `ST-500`.
- [x] Inspect desktop source and project files. No direct database access references were found.
- [x] Record the observed API details, database readback, desktop display, and source inspection in the evidence files below.

Evidence inspected or recorded:

- [`MA6-02-independent-api.txt`](evidence/MA6-02-independent-api.txt) — observed OpenAPI student statuses and independent POST result.
- [`MA6-02-database-readback.png`](evidence/MA6-02-database-readback.png) — pgAdmin query and the single `ST-500` row with ID `2186`.
- [`MA6-02-desktop-refreshed.png`](evidence/MA6-02-desktop-refreshed.png) — desktop displaying `ST-500`.
- [`MA6-02-http-only-source-inspection.txt`](evidence/MA6-02-http-only-source-inspection.txt) — HTTP client registration, project references, and source search with no direct database access references.

Expected result: the API works independently of the desktop, its routes/responses agree with OpenAPI, the desktop refreshes to show the independent API change, and one persisted change is reflected in both clients.

## Execution record

MA6-01 — **Passed**. See the observations and evidence listed above.

MA6-02 — **Passed**. The API operated without the desktop, OpenAPI listed the specified student statuses, the independent POST returned HTTP 201, pgAdmin showed one persisted row (ID 2186), the desktop displayed `ST-500`, and source inspection found no direct database access in desktop source or project files. See the evidence listed above.
