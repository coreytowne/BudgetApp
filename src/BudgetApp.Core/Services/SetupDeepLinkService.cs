namespace BudgetApp.Core.Services;

public interface ISetupDeepLinkService
{
    string? PendingClientId { get; }
    event Action<string>? SetupLinkReceived;
    bool HandleUri(string? uriString);
    string? ConsumePendingClientId();
}

public sealed class SetupDeepLinkService : ISetupDeepLinkService
{
    public const string SetupScheme = "budgetapp";
    public const string SetupHost = "setup";

    public string? PendingClientId { get; private set; }
    public event Action<string>? SetupLinkReceived;

    public static string BuildSetupUri(string androidClientId) =>
        $"{SetupScheme}://{SetupHost}?clientId={Uri.EscapeDataString(androidClientId.Trim())}";

    public static bool TryParseSetupUri(string? uriString, out string clientId)
    {
        clientId = string.Empty;
        if (string.IsNullOrWhiteSpace(uriString)
            || !Uri.TryCreate(uriString.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, SetupScheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, SetupHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var query = uri.Query.TrimStart('?');
        if (string.IsNullOrEmpty(query))
        {
            return false;
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[..idx]);
            if (string.Equals(key, "clientId", StringComparison.OrdinalIgnoreCase))
            {
                var value = Uri.UnescapeDataString(pair[(idx + 1)..]).Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    clientId = value;
                    return true;
                }
            }
        }

        return false;
    }

    public bool HandleUri(string? uriString)
    {
        if (!TryParseSetupUri(uriString, out var clientId))
        {
            return false;
        }

        PendingClientId = clientId;
        SetupLinkReceived?.Invoke(clientId);
        return true;
    }

    public string? ConsumePendingClientId()
    {
        var value = PendingClientId;
        PendingClientId = null;
        return value;
    }
}
