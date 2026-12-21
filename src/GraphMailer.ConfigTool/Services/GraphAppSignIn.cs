using GraphMailer.Service.Infrastructure.Certificates;
using Microsoft.Graph;
using Microsoft.Identity.Client;
using Microsoft.Kiota.Abstractions.Authentication;
using System.Threading;

namespace GraphMailer.ConfigTool.Services;

/// <summary>
/// App-only sign-in to Microsoft Graph with the credentials as they stand in the Configuration
/// Tool, saved or not. Used by the connection test, the permission check and the group lookup
/// for the SendAs script. It is the same client-credentials flow the service uses, so the token
/// (and its <c>roles</c> claim) is exactly the one the service would get.
/// </summary>
internal static class GraphAppSignIn
{
    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];

    /// <summary>Acquires an app-only Graph token.</summary>
    /// <param name="tenantId">Entra ID tenant ID.</param>
    /// <param name="clientId">Application (client) ID.</param>
    /// <param name="clientSecret">Client secret, or null for certificate sign-in.</param>
    /// <param name="certThumbprint">Certificate thumbprint, or null for secret sign-in.</param>
    /// <param name="ct">Cancellation token.</param>
    internal static async Task<AuthenticationResult> AcquireTokenAsync(
        string tenantId,
        string clientId,
        string? clientSecret,
        string? certThumbprint,
        CancellationToken ct)
    {
        var builder = ConfidentialClientApplicationBuilder.Create(clientId).WithTenantId(tenantId);
        IConfidentialClientApplication msal;

        if (!string.IsNullOrWhiteSpace(certThumbprint))
        {
            var cert = CertificateStoreService.FindByThumbprint(certThumbprint)
                ?? throw new InvalidOperationException(
                    $"Certificate with thumbprint '{certThumbprint}' was not found " +
                    "in the certificate store.");
            msal = builder.WithCertificate(cert).Build();
        }
        else if (!string.IsNullOrWhiteSpace(clientSecret))
        {
            msal = builder.WithClientSecret(clientSecret).Build();
        }
        else
        {
            throw new InvalidOperationException(
                "No sign-in method is set. Enter a client secret or select a certificate " +
                "on the Graph API page first.");
        }

        return await msal.AcquireTokenForClient(Scopes).ExecuteAsync(ct);
    }

    /// <summary>A Graph client that sends a freshly acquired app-only token with every request.</summary>
    internal static async Task<GraphServiceClient> CreateClientAsync(
        string tenantId,
        string clientId,
        string? clientSecret,
        string? certThumbprint,
        CancellationToken ct)
    {
        var token = await AcquireTokenAsync(tenantId, clientId, clientSecret, certThumbprint, ct);
        return new GraphServiceClient(
            new BaseBearerTokenAuthenticationProvider(new StaticBearerProvider(token.AccessToken)));
    }

    /// <summary>
    /// Returns the pre-acquired token for every request. The Configuration Tool's calls are
    /// short, so the token cannot expire in between.
    /// </summary>
    private sealed class StaticBearerProvider(string accessToken) : IAccessTokenProvider
    {
        public Task<string> GetAuthorizationTokenAsync(
            Uri uri,
            Dictionary<string, object>? additionalAuthenticationContext = null,
            CancellationToken ct = default)
            => Task.FromResult(accessToken);

        public AllowedHostsValidator AllowedHostsValidator { get; } = new();
    }
}
