# MA6-01 — Desktop responsiveness observations

**Observed result: Passed.**

- The development HTTP delay was enabled at 3000 ms.
- The app responded without freezing while the delay was active.
- While the API was unavailable, database counts were 4 students, 7 equipment, 4 borrowings, and 3 active borrowings.
- The outage screenshot clearly shows: “Unable to load the catalog from the API. Check the API connection and choose Refresh to retry.”
- After the API restarted, the desktop showed 7 equipment records and 4 available.

## Evidence

- `MA6-01-delayed-loading.png` — delayed loading state.
- `MA6-01-api-unavailable.png` — outage state and displayed message.
- `MA6-01-api-recovered.png` — catalog count after restart.
