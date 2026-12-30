// Run inside the environment's concurrency group, with the branch history fetched.
using System.Net.Http.Headers;
using System.Text.Json;

if (args is ["--test"])
{
    await Test();
    return;
}

static string Required(string name) => Environment.GetEnvironmentVariable(name)
    ?? throw new InvalidOperationException($"Missing {name}");

using var client = new HttpClient
{
    BaseAddress = new Uri($"{Required("GITHUB_API_URL")}/repos/{Required("GITHUB_REPOSITORY")}/")
};
client.DefaultRequestHeaders.UserAgent.ParseAdd("FinanceManager-CI/1.0");
client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Required("GH_TOKEN"));

var newer = await FindMigration(Required("GITHUB_REF_NAME"), Required("GITHUB_SHA"),
    File.ReadLines(args.Single()), path => client.GetStringAsync(path));
if (newer != null)
{
    var notice = $"Skipping migration and Azure deployment. Newer revision {newer} already reached EF migrations.";
    Console.WriteLine($"::notice::{notice}");
    File.AppendAllText(Required("GITHUB_STEP_SUMMARY"), notice + "\n");
}
File.AppendAllText(Required("GITHUB_OUTPUT"), $"deploy={(newer == null ? "true" : "false")}\n");

static async Task<string?> FindMigration(string branch, string sha, IEnumerable<string> descendants,
    Func<string, Task<string>> get)
{
    // A rerun can hide an earlier migration in the default (latest attempt) jobs view.
    async IAsyncEnumerable<JsonElement> Items(string query, string key)
    {
        for (var page = 1; ; page++)
        {
            using var response = JsonDocument.Parse(await get($"{query}&per_page=100&page={page}"));
            var items = response.RootElement.GetProperty(key);
            foreach (var item in items.EnumerateArray())
                yield return item;
            if (items.GetArrayLength() < 100)
                yield break;
        }
    }

    foreach (var candidate in descendants.Where(commit => commit != sha))
    {
        await foreach (var run in Items($"actions/workflows/ci.yml/runs?branch={branch}&event=push&head_sha={candidate}", "workflow_runs"))
        {
            var id = run.GetProperty("id").GetInt64();
            await foreach (var job in Items($"actions/runs/{id}/jobs?filter=all", "jobs"))
            {
                if (!job.GetProperty("name").GetString()!.StartsWith("Deploy to Azure Web App (", StringComparison.Ordinal))
                    continue;

                if (job.GetProperty("status").GetString() is "queued" or "waiting" or "pending" ||
                    job.GetProperty("conclusion").GetString() == "skipped")
                    continue;

                foreach (var step in job.GetProperty("steps").EnumerateArray())
                    if (step.GetProperty("name").GetString() == "Apply EF migrations" &&
                        step.GetProperty("conclusion").GetString() != "skipped" &&
                        step.GetProperty("started_at").ValueKind == JsonValueKind.String)
                        return candidate;
            }
        }
    }
    return null;
}

static async Task Test()
{
    const string Runs = """{"workflow_runs":[{"id":42}]}""";
    const string Jobs = """
        {"jobs":[{"status":"completed","conclusion":"failure","name":"Deploy to Azure Web App (develop)","steps":[
          {"name":"Apply EF migrations","conclusion":"success","started_at":"2026-12-29T00:00:00Z"}]}]}
        """;
    Task<string?> Check(string[] descendants, string jobs = Jobs, string runs = Runs) =>
        FindMigration("develop", "current", descendants, path =>
            Task.FromResult(path.StartsWith("actions/workflows/") ? runs : jobs));

    if (await Check(["newer"]) != "newer" ||
        await Check(["newer"], Jobs.Replace("success", "failure")) != "newer" ||
        await Check([]) != null || // Newest commit, older revisions excluded by git.
        await Check(["newer"], """{"jobs":[{"name":"build"}]}""") != null ||
        await Check(["newer"], runs: """{"workflow_runs":[]}""") != null ||
        await Check(["current"]) != null ||
        await Check(["queued"], Jobs.Replace("completed", "queued")) != null ||
        await Check(["skipped"], Jobs.Replace("success", "skipped")) != null)
        throw new Exception("Unexpected deployment decision");

    try
    {
        await FindMigration("main", "current", ["newer"], _ => throw new HttpRequestException());
        throw new Exception("API failure did not stop deployment");
    }
    catch (HttpRequestException) { }
    Console.WriteLine("Deployment guard tests passed.");
}
