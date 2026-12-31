using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace RgbSync.Core.Hue;

/// <summary>The device at the bridge's address couldn't prove that it is the bridge, so nothing was sent to it.</summary>
public sealed class HueCertificateException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// The encrypted connection to the bridge. Bridges carry a certificate from Philips Hue's own authority with the bridge's id as
/// its name. Both are checked, because encryption alone would not stop another device from posing as the bridge.
/// There is no way back to an unencrypted connection.
/// </summary>
public static class HueConnection
{
    /// <summary>
    /// A client for one bridge. <paramref name="expectedId"/> gives the id of the paired bridge, or an empty text when it isn't
    /// known yet. <paramref name="seen"/> gets the id of each bridge that proved who it is, on a background thread.
    /// </summary>
    public static HttpClient Create(Func<string> expectedId, Action<string> seen, X509Certificate2Collection? roots = null)
    {
        roots ??= Roots;
        var tls = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // never follow a bridge to an unencrypted address
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, chain, _) =>
                {
                    if (certificate is null) return false;
                    using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                    if (BridgeId(leaf, chain, roots) is not { } id) return false;
                    var expected = expectedId();
                    if (expected.Length > 0 && !string.Equals(id, expected, StringComparison.OrdinalIgnoreCase)) return false;
                    seen(id);
                    return true;
                },
            },
        };
        return new HttpClient(new Explain(tls)) { Timeout = TimeSpan.FromSeconds(5) };
    }

    /// <summary>The bridge's id when the certificate comes from Philips Hue, otherwise null.</summary>
    private static string? BridgeId(X509Certificate2 leaf, X509Chain? sent, X509Certificate2Collection roots)
    {
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(roots);
        policy.RevocationMode = X509RevocationMode.NoCheck; // the authority has no revocation list
        policy.DisableCertificateDownloads = true;
        if (sent != null) foreach (var e in sent.ChainElements) policy.ExtraStore.Add(e.Certificate);
        if (!chain.Build(leaf)) return null;
        var name = leaf.GetNameInfo(X509NameType.SimpleName, forIssuer: false).ToLowerInvariant();
        return name.Length == 16 && name.All(char.IsAsciiHexDigit) ? name : null;
    }

    private sealed class Explain(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("The bridge is only contacted over an encrypted connection.");
            try { return await base.SendAsync(request, ct); }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
            {
                throw new HueCertificateException("The device at this address couldn't prove that it is your Hue Bridge, so nothing was sent to it. "
                    + "Update the bridge in the Hue app. If you have a new bridge, pair Control Center with it again.", ex);
            }
        }
    }

    /// <summary>
    /// The two authorities of Philips Hue: the first for bridges since 2017, the second since 2025 (valid until 2038 and 2050).
    /// </summary>
    internal static X509Certificate2Collection Roots { get; } = Load();

    private static X509Certificate2Collection Load()
    {
        var c = new X509Certificate2Collection();
        c.ImportFromPem(Pem);
        return c;
    }

    private const string Pem = """
        -----BEGIN CERTIFICATE-----
        MIICMjCCAdigAwIBAgIUO7FSLbaxikuXAljzVaurLXWmFw4wCgYIKoZIzj0EAwIw
        OTELMAkGA1UEBhMCTkwxFDASBgNVBAoMC1BoaWxpcHMgSHVlMRQwEgYDVQQDDAty
        b290LWJyaWRnZTAiGA8yMDE3MDEwMTAwMDAwMFoYDzIwMzgwMTE5MDMxNDA3WjA5
        MQswCQYDVQQGEwJOTDEUMBIGA1UECgwLUGhpbGlwcyBIdWUxFDASBgNVBAMMC3Jv
        b3QtYnJpZGdlMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEjNw2tx2AplOf9x86
        aTdvEcL1FU65QDxziKvBpW9XXSIcibAeQiKxegpq8Exbr9v6LBnYbna2VcaK0G22
        jOKkTqOBuTCBtjAPBgNVHRMBAf8EBTADAQH/MA4GA1UdDwEB/wQEAwIBhjAdBgNV
        HQ4EFgQUZ2ONTFrDT6o8ItRnKfqWKnHFGmQwdAYDVR0jBG0wa4AUZ2ONTFrDT6o8
        ItRnKfqWKnHFGmShPaQ7MDkxCzAJBgNVBAYTAk5MMRQwEgYDVQQKDAtQaGlsaXBz
        IEh1ZTEUMBIGA1UEAwwLcm9vdC1icmlkZ2WCFDuxUi22sYpLlwJY81Wrqy11phcO
        MAoGCCqGSM49BAMCA0gAMEUCIEBYYEOsa07TH7E5MJnGw557lVkORgit2Rm1h3B2
        sFgDAiEA1Fj/C3AN5psFMjo0//mrQebo0eKd3aWRx+pQY08mk48=
        -----END CERTIFICATE-----
        -----BEGIN CERTIFICATE-----
        MIIBzDCCAXOgAwIBAgICEAAwCgYIKoZIzj0EAwIwPDELMAkGA1UEBhMCTkwxFDAS
        BgNVBAoMC1NpZ25pZnkgSHVlMRcwFQYDVQQDDA5IdWUgUm9vdCBDQSAwMTAgFw0y
        NTAyMjUwMDAwMDBaGA8yMDUwMTIzMTIzNTk1OVowPDELMAkGA1UEBhMCTkwxFDAS
        BgNVBAoMC1NpZ25pZnkgSHVlMRcwFQYDVQQDDA5IdWUgUm9vdCBDQSAwMTBZMBMG
        ByqGSM49AgEGCCqGSM49AwEHA0IABFfOO0jfSAUXGQ9kjEDzyBrcMQ3ItyA5krE+
        cyvb1Y3xFti7KlAad8UOnAx0FBLn7HZrlmIwm1QnX0fK3LPM13mjYzBhMB0GA1Ud
        DgQWBBTF1pSpsCASX/z0VHLigxU2CAaqoTAfBgNVHSMEGDAWgBTF1pSpsCASX/z0
        VHLigxU2CAaqoTAPBgNVHRMBAf8EBTADAQH/MA4GA1UdDwEB/wQEAwIBBjAKBggq
        hkjOPQQDAgNHADBEAiAk7duT+IHbOGO4UUuGLAEpyYejGZK9Z7V9oSfnvuQ5BQIg
        IYSgwwxHXm73/JgcU9lAM6c8Bmu3UE3kBIUwBs1qXFw=
        -----END CERTIFICATE-----
        """;
}
