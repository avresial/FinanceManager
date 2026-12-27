using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Domain.Identity.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Identity;

[Trait("Category", "Unit")]
public class LoginFailureMessagesTests
{
    [Fact]
    public void Demo_SaysWhatHappenedAndWhenToTryAgain()
    {
        Assert.Equal("The demo is busy right now. Please try again in about 60 minutes.",
            LoginFailureMessages.Demo(LoginResult.DemoUnavailable(TimeSpan.FromSeconds(3599))));
        Assert.Equal("Too many attempts. Please try again in less than a minute.",
            LoginFailureMessages.Demo(LoginResult.RateLimited(TimeSpan.FromSeconds(30))));
        Assert.Equal("Too many attempts. Please try again in a moment.",
            LoginFailureMessages.Demo(LoginResult.RateLimited(TimeSpan.Zero)));
        Assert.Equal("The demo could not be opened. Please try again.", LoginFailureMessages.Demo(LoginResult.Error()));
    }
}