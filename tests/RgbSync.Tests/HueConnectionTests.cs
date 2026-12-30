using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RgbSync.Core.Hue;

namespace RgbSync.Tests;

/// <summary>A stand-in bridge with real TLS on this PC, once genuine and in several fake forms.</summary>
public class HueConnectionTests
{
    private const string Id = "ecb5fafffe123456";

    private static X509Certificate2 Root(string name)
    {
        var req = new CertificateRequest("CN=" + name, ECDsa.Create(ECCurve.NamedCurves.nistP256), HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(2));
    }

    private static X509Certificate2 Leaf(X509Certificate2? root, string name)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        var (from, to) = (DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using var c = root is null ? req.CreateSelfSigned(from, to) : req.Create(root, from, to, new byte[] { 1, 2, 3 }).CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    }

    private sealed class Bridge : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public string Received { get; private set; } = "";
        public string Url => $"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/api/secret-key/lights";

        public Bridge(X509Certificate2 certificate, string answer = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}")
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(certificate);
                    var buffer = new byte[4096];
                    int n = await tls.ReadAsync(buffer);
                    Received = Encoding.ASCII.GetString(buffer, 0, n);
                    await tls.WriteAsync(Encoding.ASCII.GetBytes(answer));
                }
                catch { /* the client refused the certificate */ }
            });
        }

        public void Dispose() => _listener.Stop();
    }

    [Theory]
    [InlineData("", Id, true)]
    [InlineData("ECB5FAFFFE123456", Id, true)]
    [InlineData("ecb5fafffe999999", Id, false)] // another real bridge
    [InlineData("", "my-laptop", false)]
    public async Task OnlyTheRightBridgeGetsTheKey(string expected, string name, bool ok)
    {
        using var root = Root("root-bridge");
        using var bridge = new Bridge(Leaf(root, name));
        string seen = "";
        using var http = HueConnection.Create(() => expected, id => seen = id, new() { root });
        if (ok)
        {
            Assert.Equal("{}", await http.GetStringAsync(bridge.Url));
            Assert.Equal(Id, seen);
            Assert.Contains("secret-key", bridge.Received);
            return;
        }
        await Assert.ThrowsAsync<HueCertificateException>(() => http.GetStringAsync(bridge.Url));
        Assert.Equal("", bridge.Received + seen);
    }

    [Theory]
    [InlineData(true)]  // its own certificate, with the right id in it
    [InlineData(false)] // from an authority that only calls itself Hue's
    public async Task AFakeBridgeGetsNothing(bool selfSigned)
    {
        using var root = Root("root-bridge");
        using var other = Root("root-bridge");
        using var bridge = new Bridge(Leaf(selfSigned ? null : other, Id));
        using var http = HueConnection.Create(() => Id, _ => { }, new() { root });
        await Assert.ThrowsAsync<HueCertificateException>(() => http.GetStringAsync(bridge.Url));
        Assert.Equal("", bridge.Received);
    }

    [Fact]
    public async Task NeverUnencrypted()
    {
        using var root = Root("root-bridge");
        using var bridge = new Bridge(Leaf(root, Id), "HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:1/api/secret-key\r\nContent-Length: 0\r\n\r\n");
        using var http = HueConnection.Create(() => Id, _ => { }, new() { root });
        Assert.Equal(HttpStatusCode.Found, (await http.GetAsync(bridge.Url)).StatusCode); // not followed
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.GetAsync("http://127.0.0.1:1/api"));
    }

    [Fact]
    public void TheAuthoritiesAreTheOnesFromPhilipsHue()
    {
        Assert.Equal(new[]
        {
            "F0BD8E6509E82F774D63BC009D5388C969FE3DCF7D6D541D6351B72B898D8ACF",
            "D8B89448B2AF8E1676185AC07219EE9DCBC8F01C122A026A2A4B7B5CFE0328B8",
        }, HueConnection.Roots.Select(c => c.GetCertHashString(HashAlgorithmName.SHA256)));
    }
}
