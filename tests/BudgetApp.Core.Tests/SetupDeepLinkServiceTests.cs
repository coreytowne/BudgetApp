using BudgetApp.Core.Services;

namespace BudgetApp.Core.Tests;

public sealed class SetupDeepLinkServiceTests
{
    [Fact]
    public void BuildAndTryParse_RoundTripsClientId()
    {
        const string clientId = "123456789-abcdef.apps.googleusercontent.com";
        var uri = SetupDeepLinkService.BuildSetupUri(clientId);

        Assert.StartsWith("budgetapp://setup?clientId=", uri, StringComparison.OrdinalIgnoreCase);
        Assert.True(SetupDeepLinkService.TryParseSetupUri(uri, out var parsed));
        Assert.Equal(clientId, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com?clientId=abc")]
    [InlineData("budgetapp://other?clientId=abc")]
    [InlineData("budgetapp://setup")]
    [InlineData("budgetapp://setup?clientId=")]
    public void TryParse_InvalidUris_ReturnsFalse(string? uri)
    {
        Assert.False(SetupDeepLinkService.TryParseSetupUri(uri, out _));
    }

    [Fact]
    public void HandleUri_RaisesEventAndConsumesPendingOnce()
    {
        var service = new SetupDeepLinkService();
        string? received = null;
        service.SetupLinkReceived += id => received = id;

        const string clientId = "999-test.apps.googleusercontent.com";
        var ok = service.HandleUri(SetupDeepLinkService.BuildSetupUri(clientId));

        Assert.True(ok);
        Assert.Equal(clientId, received);
        Assert.Equal(clientId, service.ConsumePendingClientId());
        Assert.Null(service.ConsumePendingClientId());
    }
}
