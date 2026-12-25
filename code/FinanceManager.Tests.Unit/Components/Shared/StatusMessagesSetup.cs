using Bunit;
using FinanceManager.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceManager.Tests.Unit.Components.Shared;

internal static class StatusMessagesSetup
{
    /// <summary>The time a delete can be undone, in milliseconds.</summary>
    public const int UndoTime = 7000;

    /// <summary>Adds the status messages with a clock that only the test moves.</summary>
    public static StatusMessages AddStatusMessages(this BunitContext context, ManualTimeProvider? clock = null)
    {
        var messages = new StatusMessages(clock ?? new(), NullLogger<StatusMessages>.Instance);
        context.Services.AddSingleton(messages);
        return messages;
    }

    /// <summary>Presses the button of the message that is shown now.</summary>
    public static Task PressAsync(this StatusMessages messages) => messages.ActAsync(messages.Current!);
}