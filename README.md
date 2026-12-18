# ShiftLog

A small ASP.NET Core / C# / SQLite time-entry app. Record work sessions, reject overlaps for the same worker, and summarize minutes by task. Demo values are fictional.

## Run

Requires .NET SDK 10 and Python 3.12+ for the integration verifier. No Python packages are needed.

```sh
dotnet build -c Release
python verify.py
dotnet bin/Release/net10.0/ShiftLog.dll
```

Open http://127.0.0.1:8096. Record the prefilled session, then submit it again. The second submission returns a conflict while the original 60 minutes remain. Use Load worker records to query again after restart. Stop with Ctrl+C.

The default database is shiftlog.db in the working directory. Set SHIFTLOG_DB to an alternate local path whose parent exists. Override the address using --urls http://127.0.0.1:PORT. The server binds to loopback by default.

## HTTP

- POST /api/entries accepts {"worker":"demo","task":"Practice","start":"2026-11-13T09:00:00Z","end":"2026-11-13T10:00:00Z"} and returns 201.
- GET /api/entries?worker=demo returns the latest 100 sessions by start time.
- GET /api/summary?worker=demo returns total minutes per task over all entries, including those outside the latest 100.
- GET /health is a readiness endpoint.

Worker IDs use 1–40 ASCII letters, digits, underscore or hyphen, normalized to lowercase. Task names use 1–100 characters and are trimmed. Timestamps use ISO 8601 offsets, whole minutes and years 2000–2100. Duration is 1–1440 minutes. The web form explicitly treats its timestamps as UTC. Results serialize UTC timestamps. Task names group case-sensitively.

Overlaps use half-open intervals: existing start < new end AND existing end > new start. Adjacent sessions are allowed. An immediate SQLite transaction covers both the overlap query and insert so competing requests cannot both pass the check. All app writes use this path. Direct external database writes bypass the application overlap rule.

Invalid input returns 400, overlap returns 409, and exhausted database lock waits return 503. Identical retries return 409 and keep the original row. There is no separate idempotency key.

## Structure and validation

Program.cs defines HTTP routes and input checks. ShiftStore.cs owns SQL and explicit transactions. wwwroot/index.html provides the page and renders returned data through textContent. verify.py starts the actual built app on loopback with an isolated temporary database and tests HTTP, contention and restart persistence.

Eight integration tests cover adjacent/overlapping intervals, worker isolation, eight concurrent inserts, validation, offset normalization, parameterized text and persistence. GitHub Actions builds and runs the same verifier.

## Limits

Local reference demo with append-only records, no authentication, editing, deletion, payroll rules or cloud deployment. SQLite serializes writers and this demo has no production throughput claim. Calendar/DST handling belongs to the caller; the form uses UTC to keep the example explicit. Later schema changes require an explicit migration plan.

## Project scope

This is an AI-assisted portfolio project for local use with sample data.
