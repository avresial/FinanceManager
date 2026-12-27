using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Import.Dtos;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Transactions.Import.Controllers;

[Trait("Category", "Integration")]
public class CsvHeaderMappingControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private static readonly Mock<ICsvHeaderMappingService> _mappingServiceMock = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        _mappingServiceMock.Reset();

        _mappingServiceMock
            .Setup(x => x.GetSuggestedMappingsAsync(It.IsAny<IEnumerable<string>>(), false))
            .ReturnsAsync([new HeaderMappingResultDto("Posting Date", "PostingDate")]);
        services.AddSingleton(_mappingServiceMock.Object);
    }

    [Fact]
    public async Task SuggestMappings_WithHeaders_ReturnsSuggestions()
    {
        Authorize("user", 1, UserRole.User);

        var response = await Client.PostAsJsonAsync("api/CsvHeaderMapping/SuggestMappings", new[] { "Posting Date" }, TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);
        var suggestions = await response.Content.ReadFromJsonAsync<List<HeaderMappingResultDto>>(TestContext.Current.CancellationToken);
        Assert.Equal("PostingDate", Assert.Single(suggestions!).MappedFieldName);
        _mappingServiceMock.Verify(x => x.GetSuggestedMappingsAsync(It.Is<IEnumerable<string>>(headers => headers.SequenceEqual(new[] { "Posting Date" })), false), Times.Once);
    }
}