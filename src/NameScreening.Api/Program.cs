using NameScreening.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var env = sp.GetRequiredService<IWebHostEnvironment>();
    var path = config["Watchlist:Path"] ?? "data/watchlist.sample.csv";
    var fullPath = Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path);

    var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Watchlist");
    var index = new WatchlistIndex(WatchlistCsvLoader.Load(fullPath));
    logger.LogInformation("Loaded {Entries} watchlist entries ({Names} names) from {Path}",
        index.Entries.Count, index.NameCount, fullPath);
    return index;
});
builder.Services.AddSingleton(sp => new NameMatcher(
    sp.GetRequiredService<WatchlistIndex>(),
    new MatcherOptions
    {
        Threshold = builder.Configuration.GetValue("Matching:Threshold", 0.88),
        MaxMatches = builder.Configuration.GetValue("Matching:MaxMatches", 5)
    }));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// Load the watchlist at startup rather than on the first request.
_ = app.Services.GetRequiredService<NameMatcher>();

const int MaxNameLength = 200;
const int MaxBatchSize = 1_000;

app.MapGet("/health", (WatchlistIndex index) => Results.Ok(new
{
    status = "healthy",
    watchlistEntries = index.Entries.Count,
    indexedNames = index.NameCount
}));

app.MapPost("/api/screenings", (ScreeningRequest request, NameMatcher matcher) =>
{
    var errors = Validate(request);
    return errors.Count > 0 ? Results.ValidationProblem(errors) : Results.Ok(matcher.Screen(request));
});

app.MapPost("/api/screenings/batch", (List<ScreeningRequest> requests, NameMatcher matcher) =>
{
    if (requests.Count is 0 or > MaxBatchSize)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["requests"] = [$"Send between 1 and {MaxBatchSize} requests."]
        });
    }

    var errors = requests.SelectMany((r, i) => Validate(r).Select(e => ($"[{i}].{e.Key}", e.Value)))
        .ToDictionary(e => e.Item1, e => e.Value);
    if (errors.Count > 0)
    {
        return Results.ValidationProblem(errors);
    }

    var results = new ScreeningResult[requests.Count];
    Parallel.For(0, requests.Count, i => results[i] = matcher.Screen(requests[i]));
    return Results.Ok(results);
});

app.Run();

static Dictionary<string, string[]> Validate(ScreeningRequest request)
{
    var errors = new Dictionary<string, string[]>();
    if (string.IsNullOrWhiteSpace(request.ReferenceId))
    {
        errors["referenceId"] = ["referenceId is required."];
    }

    if (string.IsNullOrWhiteSpace(request.Name))
    {
        errors["name"] = ["name is required."];
    }
    else if (request.Name.Length > MaxNameLength)
    {
        errors["name"] = [$"name must be at most {MaxNameLength} characters."];
    }

    return errors;
}

public partial class Program;
