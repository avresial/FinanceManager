using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Dtos;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.TransactionRules;

/// <summary>Stands in for the API of the rules. It keeps them, writes down every call and can fail or wait on request.</summary>
internal sealed class TransactionRulesApi : HttpMessageHandler
{
    private readonly Dictionary<string, TaskCompletionSource> _gates = [];

    public List<TransactionRuleDto> Rules { get; } = [];
    public List<string> Labels { get; } = ["Dining", "Groceries", "Transport", "Travel"];
    /// <summary>The names of the calls, in the order they came.</summary>
    public List<string> Calls { get; } = [];
    /// <summary>The calls that the page gave up while they were held.</summary>
    public HashSet<string> GivenUp { get; } = [];
    /// <summary>The calls that answer with an error.</summary>
    public HashSet<string> Failing { get; } = [];
    /// <summary>The calls that never get an answer. They still do their work.</summary>
    public HashSet<string> Lost { get; } = [];
    public string? Refusal { get; set; }
    public List<TransactionRuleTestResultDto> TestResults { get; set; } = [];
    public Func<TransactionRulePreviewFacts, TransactionRuleEngineResult> Answer { get; set; } = _ => new();
    public CreateTransactionRule? Created { get; private set; }
    public CreateTransactionRule? Tested { get; private set; }
    public UpdateTransactionRule? Updated { get; private set; }
    public ApplyTransactionRules? Applied { get; private set; }
    public TransactionRulePreviewFacts? Asked { get; private set; }

    public string[] Order => [.. Rules.Select(rule => rule.Name)];

    /// <summary>Lets the next calls of this kind wait until the result is completed.</summary>
    public TaskCompletionSource Hold(string call) => _gates[call] = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Count(string call) => Calls.ToArray().Count(x => x == call);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var call = path.Contains("FinancialLabel", StringComparison.Ordinal) ? "labels" : (request.Method.Method, path.Split('/')[^1]) switch
        {
            ("GET", _) => "list",
            ("PUT", _) => "update",
            ("PATCH", _) => "enabled",
            ("DELETE", _) => "delete",
            (_, "TransactionRules") => "create",
            (_, var last) => last,
        };
        Calls.Add(call);
        if (_gates.TryGetValue(call, out var gate))
        {
            try
            {
                await gate.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                GivenUp.Add(call);
                throw;
            }
        }

        if (Failing.Contains(call)) return new(HttpStatusCode.ServiceUnavailable);
        if (Refusal is string refusal && call is "create" or "update") return new(HttpStatusCode.BadRequest) { Content = new StringContent(refusal) };

        var response = await AnswerAsync(call, request, cancellationToken);
        if (Lost.Contains(call)) throw new HttpRequestException("No answer.");
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    }

    private async Task<object?> AnswerAsync(string call, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        switch (call)
        {
            case "labels":
                return request.RequestUri!.AbsolutePath.EndsWith("get-count", StringComparison.Ordinal)
                    ? Labels.Count
                    : Labels.Select((name, index) => new FinancialLabel { Id = index + 1, Name = name }).ToList();
            case "list":
                return Rules.ToList();
            case "create":
                Created = await ReadAsync<CreateTransactionRule>();
                Rules.Add(new(Guid.NewGuid(), Created.Name, Rules.Count + 1, Created.IsEnabled, Created.StopProcessing, Created.Conditions, Created.Actions, DateTime.UnixEpoch, null));
                return Rules[^1];
            case "update":
                Updated = await ReadAsync<UpdateTransactionRule>();
                return Change(rule => rule with
                {
                    Name = Updated.Name,
                    Conditions = Updated.Conditions,
                    Actions = Updated.Actions,
                    IsEnabled = Updated.IsEnabled,
                    StopProcessing = Updated.StopProcessing,
                    UpdatedAt = DateTime.UnixEpoch.AddMinutes(Calls.Count),
                });
            case "enabled":
                var isOn = await ReadAsync<bool>();
                return Change(rule => rule with { IsEnabled = isOn, UpdatedAt = DateTime.UnixEpoch.AddMinutes(Calls.Count) });
            case "delete":
                Rules.RemoveAll(rule => request.RequestUri!.AbsolutePath.EndsWith(rule.Id.ToString(), StringComparison.Ordinal));
                return null;
            case "reorder":
                var order = (await ReadAsync<ReorderTransactionRules>()).RuleIds;
                Assert.Equal(Rules.Select(rule => rule.Id).Order(), order.Order());
                List<TransactionRuleDto> ordered = [.. order.Select((id, index) => Rules.Single(rule => rule.Id == id) with { Order = index + 1 })];
                Rules.Clear();
                Rules.AddRange(ordered);
                return ordered;
            case "preview":
                Asked = await ReadAsync<TransactionRulePreviewFacts>();
                return Answer(Asked);
            case "test":
                Tested = await ReadAsync<CreateTransactionRule>();
                return TestResults;
            case "apply":
                Applied = await ReadAsync<ApplyTransactionRules>();
                return new TransactionRuleApplyResultDto(1240, 3);
            default:
                throw new InvalidOperationException($"The page called {request.Method} {request.RequestUri}.");
        }

        async Task<T> ReadAsync<T>() => (await request.Content!.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, cancellationToken))!;

        TransactionRuleDto Change(Func<TransactionRuleDto, TransactionRuleDto> change)
        {
            var place = Rules.FindIndex(rule => request.RequestUri!.AbsolutePath.Contains(rule.Id.ToString(), StringComparison.Ordinal));
            return Rules[place] = change(Rules[place]);
        }
    }
}