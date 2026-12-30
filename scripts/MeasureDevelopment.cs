#:property PublishAot=false
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var local = args is ["--local-smoke"];
var samples = local ? 1 : 20;
if (args is ["--test"])
{
    var values = Enumerable.Range(1, samples).Reverse().Select(i => (double)i).ToList();
    if (Percentiles(values) != (10.5, 19) || Percentiles([5, 1, 2]) != (2, 5))
        throw new InvalidDataException();
    Console.WriteLine("Percentiles passed.");
    return 0;
}

var phase = "development deployment verification";
try
{
    if (!local && args is not ([] or ["--baseline-only"]))
        throw new ArgumentException();
    var target = Environment.GetEnvironmentVariable("FM_DEV_URL");
    if (string.IsNullOrWhiteSpace(target))
        throw new InvalidOperationException();
    var revision = local ? "local smoke test" : VerifyDeployment(target);
    if (local && new Uri(target) is not { Scheme: "http", Host: "127.0.0.1", UserInfo: "", AbsolutePath: "/", Query: "", Fragment: "" })
        throw new InvalidOperationException();
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri(target),
        Timeout = TimeSpan.FromSeconds(30)
    };
    Console.WriteLine($"{DateTime.UtcNow:O} develop {revision}");
    var first = await Send("first liveness", HttpMethod.Get, "alive");
    Console.WriteLine($"First liveness {first.Ms:F2} ms (idle unknown)");
    await Measure("Liveness", "alive");
    if (args is ["--baseline-only"])
    {
        phase = "deployment recheck";
        if (VerifyDeployment(target) != revision)
            throw new InvalidDataException();
        return 0;
    }
    // Use the public demo button's values. Never accept caller-supplied credentials.
    phase = "public demo configuration";
    using var settings = JsonDocument.Parse(File.ReadAllText("code/FinanceManager/wwwroot/appsettings.json"));
    var password = settings.RootElement.GetProperty("GuestAccount").GetProperty("Password").GetString();
    var login = (await Send("demo login", HttpMethod.Post, "api/Login", new { userName = "Guest", password })).Data;
    var owner = login.GetProperty("userId").GetInt32();
    if (owner >= 0)
        throw new InvalidDataException();
    client.DefaultRequestHeaders.Authorization = new("Bearer", login.GetProperty("accessToken").GetString());

    var end = DateTime.UtcNow.Date;
    var start = end.AddMonths(-6);
    var dates = $"start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}";
    var range = $"{owner}/0/{start:yyyy-MM-dd}/{end:yyyy-MM-dd}";
    var log = $"api/TransactionLog/RangeChange/{owner}?{dates}";
    var size = await Count(log);
    Console.WriteLine($"{start:d} to {end:d}, {size} transactions");
    if (size <= 0)
        throw new InvalidDataException();

    await Measure("Dashboard", $"api/Dashboard/overview?userId={owner}&currencyId=0&{dates}");
    await Measure("MoneyFlow", $"api/MoneyFlow/GetClosingBalance/{range}");
    await Measure("Assets", $"api/Assets/GetAssetsTimeSeries/{range}");
    await Measure("Analysis", $"api/ExpenseDistribution/GetExpenseDistribution/{range}");

    const string cash = "api/transactions/cash";
    List<double> writes = [];
    for (var i = 0; i <= samples; i++)
    {
        var marker = $"Benchmark {Guid.NewGuid():N}";
        var result = await Send("cash append", HttpMethod.Post, cash, new
        {
            currencyId = 0, postingDate = end, valueChange = -25, description = marker
        });
        var id = result.Data.GetProperty("entryId").GetInt64();
        if (result.Data.GetProperty("description").GetString() != marker || id <= 0)
            throw new InvalidDataException();
        await Send("cash delete", HttpMethod.Delete, $"{cash}/{id}");
        if (await Count(log + $"&search={marker}") != 0 || await Count(log) != size)
            throw new InvalidDataException();
        if (i > 0)
            writes.Add(result.Ms);
    }
    Report("Cash append", writes);
    phase = "deployment recheck";
    if (!local && VerifyDeployment(target) != revision)
        throw new InvalidDataException();
    Console.WriteLine($"Finished {DateTime.UtcNow:O}");

    async Task<int> Count(string path) =>
        (await Send("transaction count", HttpMethod.Get, path)).Data.EnumerateArray().Sum(x => x.GetProperty("count").GetInt32());

    async Task Measure(string name, string path)
    {
        List<double> times = [];
        for (var i = 0; i <= samples; i++)
        {
            var result = await Send(name, HttpMethod.Get, path);
            if (path != "alive" && result.Data.ToString() is "" or "[]" or "{}")
                throw new InvalidDataException();
            if (i > 0)
                times.Add(result.Ms);
        }
        Report(name, times);
    }

    async Task<(double Ms, JsonElement Data)> Send(string name, HttpMethod method, string path, object? body = null)
    {
        phase = name;
        await Task.Delay(1000);
        using var request = new HttpRequestMessage(method, path);
        if (body != null)
            request.Content = JsonContent.Create(body);
        var started = Stopwatch.GetTimestamp();
        using var response = await client.SendAsync(request);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        phase = $"{name} HTTP {(int)response.StatusCode}";
        response.EnsureSuccessStatusCode();
        if (method == HttpMethod.Delete || path == "alive")
            return (ms, default);
        return (ms, await response.Content.ReadFromJsonAsync<JsonElement>());
    }
}
catch (Exception error)
{
    // Exceptions may contain the destination or response details.
    Console.Error.WriteLine($"Stopped at {phase} ({error.GetType().Name}). Discard incomplete run.");
    return 1;
}
return 0;

static string VerifyDeployment(string target)
{
    var deployment = Latest("?environment=development&per_page=1");
    var status = Latest($"/{deployment.GetProperty("id").GetInt64()}/statuses");
    if (deployment.GetProperty("ref").GetString() != "develop" ||
        deployment.GetProperty("environment").GetString() != "development" ||
        status.GetProperty("environment").GetString() != "development" ||
        status.GetProperty("state").GetString() != "success" ||
        !target.StartsWith("https://", StringComparison.Ordinal) ||
        !MatchesDeployment(status, target))
        throw new InvalidOperationException();
    return deployment.GetProperty("sha").GetString()!;

    // Azure can assign a regional hostname while the workflow displays the short alias.
    static bool MatchesDeployment(JsonElement status, string target)
    {
        var alias = new Uri(status.GetProperty("environment_url").GetString()!);
        var uri = new Uri(target);
        var job = long.Parse(status.GetProperty("log_url").GetString()!.Split('/').Last());
        var output = Process.RunAndCaptureText("gh", ["api", "--allow-escape-sequences",
            $"repos/avresial/FinanceManager/actions/jobs/{job}/logs"]);
        const string label = "App Service Application URL: ";
        var line = output.StandardOutput.Split('\n').Single(x => x.Contains(label));
        return output.ExitStatus.ExitCode == 0 && uri.AbsolutePath == "/" && uri.UserInfo == "" &&
            uri.Query == "" && uri.Fragment == "" && uri.IsDefaultPort &&
            uri.Host.EndsWith(".azurewebsites.net", StringComparison.OrdinalIgnoreCase) &&
            (uri.Host == alias.Host || uri.Host.StartsWith(alias.Host.Split('.')[0] + "-", StringComparison.OrdinalIgnoreCase)) &&
            target == line.Split(label).Last().Trim();
    }

    static JsonElement Latest(string suffix)
    {
        var result = Process.RunAndCaptureText("gh", ["api", "repos/avresial/FinanceManager/deployments" + suffix]);
        if (result.ExitStatus.ExitCode != 0)
            throw new InvalidOperationException();
        return JsonSerializer.Deserialize<JsonElement>(result.StandardOutput)[0];
    }
}

static void Report(string name, List<double> times)
{
    var (median, p95) = Percentiles(times);
    Console.WriteLine($"{name} n={times.Count} P50={median:F2} P95={p95:F2} ms");
}

static (double Median, double P95) Percentiles(List<double> times)
{
    times.Sort();
    var mid = times.Count / 2;
    var median = (times[(times.Count - 1) / 2] + times[mid]) / 2;
    return (median, times[(int)Math.Ceiling(times.Count * 0.95) - 1]);
}
