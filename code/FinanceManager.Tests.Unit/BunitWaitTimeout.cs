using Bunit;
using System.Runtime.CompilerServices;

namespace FinanceManager.Tests.Unit;

internal static class BunitWaitTimeout
{
    // bUnit gives up after one second, which a busy CI runner can spend before the first render. A wait still ends as soon as its
    // condition holds, so a longer limit costs time only when a test really fails.
    [ModuleInitializer]
    internal static void Extend() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(15);
}
