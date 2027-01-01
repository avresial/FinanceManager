using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace FinanceManager.Tests.Unit.Pwa;

public class IndexHtmlCharsetTests
{
    [Fact]
    public void Head_DeclaresUtf8_AsFirstTag()
    {
        string path = Path.Combine(GetRepositoryRoot(), "code", "FinanceManager", "wwwroot", "index.html");

        Assert.Matches(new Regex(@"<head>\s*<meta charset=""utf-8"">"), File.ReadAllText(path));
    }

    private static string GetRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "code", "FinanceManager", "wwwroot")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return directory.FullName;
    }
}