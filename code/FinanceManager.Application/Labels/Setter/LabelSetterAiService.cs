using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Labels.Setter;

internal sealed class LabelSetterAiService(
    ITransactionEntryRepository<CashEntry> currencyEntryRepository,
    IFinancialLabelsRepository financialLabelsRepository,
    ILabelSetterPromptProvider promptProvider,
    LabelAssignmentResponseParser responseParser,
    LabelAssignmentValidator assignmentValidator,
    IChatClient chatClient,
    ILogger<LabelSetterAiService> logger) : ILabelSetterAiService
{
    private const string _systemPrompt = "You are a finance assistant that outputs strict JSON.";
    private const string _modelId = "gpt-5-mini";

    public async Task<Dictionary<long, string>> AssignLabels(
        int userId,
        IReadOnlyCollection<long> entryIds,
        CancellationToken cancellationToken = default)
    {
        if (userId == 0 || entryIds.Count == 0)
            return [];

        var allLabels = await financialLabelsRepository.GetLabels(cancellationToken).ToListAsync(cancellationToken);
        if (allLabels.Count == 0)
        {
            logger.LogInformation("No labels defined in the system - skipping label assignment.");
            return [];
        }

        var availableLabels = string.Join(", ", allLabels.Select(l => l.Name));
        var labelNameSet = new HashSet<string>(allLabels.Select(l => l.Name), FinancialLabelNames.Comparer);

        logger.LogTrace("Retrieving {Count} entries for label assignment.", entryIds.Count);

        var entries = await currencyEntryRepository.GetByIds(userId, entryIds, cancellationToken);
        if (entries.Count == 0)
        {
            logger.LogTrace("No entries found for {Count} entry IDs.", entryIds.Count);
            return [];
        }

        logger.LogTrace("Retrieved {Count} entries. Building CSV...", entries.Count);

        var csv = AiEntryCsvBuilder.BuildForCurrencyLabeling(entries);
        var prompt = await promptProvider.BuildPromptAsync(availableLabels, csv, cancellationToken);

        try
        {
            logger.LogDebug("Sending {Count} entries to AI model for label assignment.", entries.Count);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, _systemPrompt),
                new(ChatRole.User, prompt)
            };
            var chatOptions = new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.Json,
                ModelId = _modelId
            };
            var response = await chatClient.GetResponseAsync(messages, chatOptions, cancellationToken);
            var content = response.Text;
            if (string.IsNullOrWhiteSpace(content))
            {
                logger.LogWarning("AI model returned empty response for label assignment batch.");
                return [];
            }

            var parsed = responseParser.Parse(content);
            logger.LogDebug("Parsed {Count} assignments from AI response.", parsed.Count);

            var result = assignmentValidator.Validate(parsed, [.. entries.Select(e => e.EntryId)], labelNameSet);

            logger.LogDebug("Valid assignments after filtering: {Count} out of {ParsedCount}.", result.Count, parsed.Count);

            return result;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "AI label assignment cancelled for {Count} entries.", entryIds.Count);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "AI label assignment cancelled or timed out for {Count} entries.", entryIds.Count);
            return [];
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "AI model label assignment failed for batch of {Count} entries.", entryIds.Count);
            return [];
        }
    }
}