using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Services;

[Trait("Category", "Unit")]
public class AdminUserListTests
{
    private static readonly DateTime _now = new(2026, 7, 15, 9, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(799, 1000, 79, false)]
    [InlineData(800, 1000, 80, true)]
    [InlineData(1200, 1000, 120, true)]
    [InlineData(2_000_000_000, 2_100_000_000, 95, true)]
    [InlineData(5, 0, 0, false)]
    public void NearLimit_StartsAt80Percent(int used, int total, int percentage, bool isNear)
    {
        var user = User(1, used: used, total: total);
        Assert.Equal(percentage, AdminUserList.UsedPercentage(user));
        Assert.Equal(isNear, AdminUserList.IsNearLimit(user));
    }

    [Fact]
    public void Select_NearLimit_PutsTheFullestFirst()
    {
        UserDetails[] users = [User(1, used: 85), User(2, used: 99), User(3, used: 10)];
        Assert.Equal([2, 1], AdminUserList.Select(users, "", UserListFilter.NearLimit).Select(x => x.UserId));
    }

    [Fact]
    public void Select_SameDay_KeepsTheOrderOfIds_AndNeverSignedInComesLast()
    {
        UserDetails[] users = [User(3, _now), User(1), User(2, _now)];
        Assert.Equal([2, 3, 1], AdminUserList.Select(users, "", UserListFilter.Everyone).Select(x => x.UserId));
    }

    [Theory]
    [InlineData("USER2", new[] { 2 })]
    [InlineData(" 1 ", new[] { 1 })]
    [InlineData("example", new[] { 1, 2 })]
    [InlineData("other", new int[0])]
    public void Select_SearchesTheAddressAndTheWholeId(string search, int[] expected)
    {
        UserDetails[] users = [User(1, login: "first@example.test"), User(2, login: "user2@example.test")];
        Assert.Equal(expected, AdminUserList.Select(users, search, UserListFilter.Everyone).Select(x => x.UserId));
    }

    [Theory]
    [InlineData(0, "Today", "Signed in today")]
    [InlineData(1, "Yesterday", "Signed in yesterday")]
    [InlineData(2, "2 days ago", "Signed in 2 days ago")]
    [InlineData(30, "30 days ago", "Signed in 30 days ago")]
    [InlineData(null, "Never signed in", "Never signed in")]
    public void LastSignIn_IsRelativeForAMonth(int? daysAgo, string text, string sentence)
    {
        DateTime? day = daysAgo is int days ? _now.Date.AddDays(-days) : null;
        Assert.Equal(text, AdminUserList.LastSignIn(day, _now));
        Assert.Equal(sentence, AdminUserList.LastSignInSentence(day, _now));
    }

    [Fact]
    public void LastSignIn_LongerAgo_IsADate()
    {
        var day = _now.Date.AddDays(-31);
        Assert.Contains("2026", AdminUserList.LastSignIn(day, _now));
        Assert.StartsWith("Signed in on ", AdminUserList.LastSignInSentence(day, _now));
    }

    private static UserDetails User(int id, DateTime? lastLogin = null, int used = 0, int total = 100, string login = "x@example.test") =>
        new() { UserId = id, Login = login, LastLoggedAt = lastLogin?.Date, RecordCapacity = new() { UsedCapacity = used, TotalCapacity = total } };
}