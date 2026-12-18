using Microsoft.Data.Sqlite;
using System.Globalization;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? "http://127.0.0.1:8096");
var app = builder.Build();
var database = Environment.GetEnvironmentVariable("SHIFTLOG_DB") ?? "shiftlog.db";
var store = new ShiftStore(database);
store.Initialize();

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new { error = "Database busy. Try again shortly." });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapPost("/api/entries", (NewEntry input) =>
{
    string worker = (input.Worker ?? "").Trim().ToLowerInvariant();
    string task = (input.Task ?? "").Trim();
    if (!ShiftStore.ValidWorker(worker) || task.Length is < 1 or > 100 ||
        !ParseTimestamp(input.Start, out var startTime) || !ParseTimestamp(input.End, out var endTime))
    {
        return Results.BadRequest(new { error = "Use a worker ID, task (1–100 characters), and whole-minute timestamps in years 2000–2100." });
    }
    long start = startTime.ToUnixTimeSeconds() / 60;
    long end = endTime.ToUnixTimeSeconds() / 60;
    if (end <= start || end - start > 1440)
    {
        return Results.BadRequest(new { error = "Duration must be 1–1440 minutes." });
    }
    var entry = store.Add(worker, task, start, end);
    return entry is null
        ? Results.Conflict(new { error = "This worker already has an overlapping entry." })
        : Results.Created("/api/entries?worker=" + worker, entry);
});
app.MapGet("/api/entries", (string worker) =>
{
    worker = worker.Trim().ToLowerInvariant();
    return ShiftStore.ValidWorker(worker)
        ? Results.Ok(store.List(worker))
        : Results.BadRequest(new { error = "Invalid worker ID." });
});
app.MapGet("/api/summary", (string worker) =>
{
    worker = worker.Trim().ToLowerInvariant();
    return ShiftStore.ValidWorker(worker)
        ? Results.Ok(store.Summary(worker))
        : Results.BadRequest(new { error = "Invalid worker ID." });
});
app.Run();

static bool ParseTimestamp(string? text, out DateTimeOffset time) =>
    DateTimeOffset.TryParseExact(text,
        ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'"],
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time) &&
    time.Year is >= 2000 and <= 2100 &&
    time.Ticks % TimeSpan.TicksPerMinute == 0;

record NewEntry(string? Worker, string? Task, string? Start, string? End);
