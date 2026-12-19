using System.Net;
using System.Net.Sockets;
using System.Text;
using BudgetApp.Core.Services;

namespace BudgetApp.Maui.Services;

public sealed class MauiOAuthBrowserLauncher : IOAuthBrowserLauncher
{
    public async Task<OAuthAuthResult> AuthenticateAsync(
        string authorizationUrl,
        string redirectUri,
        CancellationToken ct = default)
    {
#if WINDOWS
        var port = GetAvailableLoopbackPort();
        var actualRedirect = $"http://127.0.0.1:{port}/callback/";
        var updatedUrl = ReplaceRedirectUri(authorizationUrl, actualRedirect);

        using var listener = new HttpListener();
        listener.Prefixes.Add(actualRedirect);
        listener.Start();

        try
        {
            await Browser.Default.OpenAsync(new Uri(updatedUrl), BrowserLaunchMode.External);

            var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromMinutes(3), ct);
            var code = context.Request.QueryString["code"];
            var error = context.Request.QueryString["error"];

            var html = string.IsNullOrEmpty(error)
                ? "<html><body style='font-family:Segoe UI,sans-serif;background:#111318;color:#e6e9ef;padding:40px;'><h2>BudgetApp connected</h2><p>You can close this browser tab and return to BudgetApp.</p></body></html>"
                : $"<html><body style='font-family:Segoe UI,sans-serif;background:#111318;color:#f87171;padding:40px;'><h2>Sign-in failed</h2><p>{WebUtility.HtmlEncode(error)}</p></body></html>";

            var buffer = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, ct);
            context.Response.OutputStream.Close();

            if (!string.IsNullOrEmpty(error))
            {
                throw new InvalidOperationException($"Google OAuth error: {error}");
            }

            if (string.IsNullOrEmpty(code))
            {
                throw new InvalidOperationException("No authorization code returned by Google.");
            }

            return new OAuthAuthResult(code, actualRedirect);
        }
        finally
        {
            listener.Stop();
        }
#elif ANDROID
        const string androidRedirect = "com.companyname.budgetapp.maui:/oauth2redirect";
        var updatedUrl = ReplaceRedirectUri(authorizationUrl, androidRedirect);

        var result = await WebAuthenticator.Default.AuthenticateAsync(
            new Uri(updatedUrl),
            new Uri(androidRedirect));

        if (!result.Properties.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            throw new InvalidOperationException("No authorization code returned by Google.");
        }

        return new OAuthAuthResult(code, androidRedirect);
#else
        await Task.CompletedTask;
        throw new PlatformNotSupportedException("Google Drive OAuth is supported on Windows and Android.");
#endif
    }

    private static string ReplaceRedirectUri(string authorizationUrl, string actualRedirect)
    {
        var separator = authorizationUrl.Contains('?') ? "&" : "?";
        return $"{authorizationUrl}{separator}redirect_uri={Uri.EscapeDataString(actualRedirect)}";
    }

#if WINDOWS
    private static int GetAvailableLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }
#endif
}
