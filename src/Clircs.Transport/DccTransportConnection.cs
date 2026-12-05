using Clircs.Users;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Clircs.Transport;

// DCC protocol engines operate on this boundary rather than owning a raw NetworkStream.
// Secure DCC can supply an SslStream-backed implementation without duplicating CHAT or SEND.
internal interface IDccTransportConnection : IAsyncDisposable
{
    Stream Stream { get; }
    string RemoteAddress { get; }
    bool IsSecure { get; }
    bool IsPeerAuthenticated { get; }
    string? SecurityProtocol { get; }
    string? PeerCertificateFingerprint { get; }
}

internal sealed class TcpDccTransportConnection : IDccTransportConnection
{
    private readonly TcpClient _client;
    private int _disposed;

    private TcpDccTransportConnection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        Stream = client.GetStream();
    }

    public Stream Stream { get; }

    public bool IsSecure => false;

    public bool IsPeerAuthenticated => false;

    public string? SecurityProtocol => null;

    public string? PeerCertificateFingerprint => null;

    public string RemoteAddress =>
        (_client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";

    public static async ValueTask<TcpDccTransportConnection> ConnectAsync(
        string address,
        int port,
        CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
            return new TcpDccTransportConnection(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static TcpDccTransportConnection FromAcceptedClient(TcpClient client) => new(client);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Stream.Dispose();
            _client.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}

public sealed record DccCertificateAuthentication(
    Func<X509Certificate2?> LoadLocalCertificate,
    Func<SdccPeerCertificate, CancellationToken, ValueTask<bool>> VerifyPeerAsync,
    CancellationToken? TrustCancellationToken = null)
{
    internal X509Certificate2 OpenLocalCertificate() =>
        LoadLocalCertificate()
        ?? throw new InvalidOperationException("No SDCC certificate configured.");

    internal void RequireSecureTransport(bool secure)
    {
        if (!secure)
        {
            throw new InvalidOperationException("DCC certificate authentication requires TLS.");
        }
    }
}

internal sealed class TlsDccTransportConnection : IDccTransportConnection
{
    private static readonly Lazy<X509Certificate2> ServerCertificate = new(CreateServerCertificate);
    private readonly IDccTransportConnection _inner;
    private readonly SslStream _stream;
    private readonly X509Certificate2? _localCertificate;
    private int _disposed;

    private TlsDccTransportConnection(
        IDccTransportConnection inner,
        SslStream stream,
        string? peerCertificateFingerprint,
        X509Certificate2? localCertificate)
    {
        _inner = inner;
        _stream = stream;
        PeerCertificateFingerprint = peerCertificateFingerprint;
        _localCertificate = localCertificate;
    }

    public Stream Stream => _stream;

    public string RemoteAddress => _inner.RemoteAddress;

    public bool IsSecure => true;

    public bool IsPeerAuthenticated => _localCertificate is not null;

    public string? SecurityProtocol => _stream.SslProtocol.ToString();

    public string? PeerCertificateFingerprint { get; }

    public static async ValueTask<TlsDccTransportConnection> ConnectAsync(
        string address,
        int port,
        CancellationToken cancellationToken,
        DccCertificateAuthentication? authentication = null)
    {
        TcpDccTransportConnection? inner = null;
        X509Certificate2? localCertificate = null;
        SslStream? stream = null;
        byte[]? peerCertificate = null;
        try
        {
            localCertificate = authentication?.OpenLocalCertificate();
            var certificateContext = CreateLocalCertificateContext(localCertificate);
            inner = await TcpDccTransportConnection.ConnectAsync(address, port, cancellationToken)
                .ConfigureAwait(false);
            stream = new SslStream(
                inner.Stream,
                leaveInnerStreamOpen: true,
                (_, certificate, _, _) =>
                {
                    if (certificate is not null) peerCertificate = certificate.GetRawCertData();
                    return certificate is not null;
                });
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = address,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ClientCertificateContext = certificateContext,
                CertificateChainPolicy = CreatePeerChainPolicy(authentication),
                AllowTlsResume = authentication is null,
                AllowRenegotiation = authentication is null
            }, cancellationToken).ConfigureAwait(false);
            var fingerprint = await VerifyPeerCertificateAsync(peerCertificate, authentication, cancellationToken)
                .ConfigureAwait(false);
            return new TlsDccTransportConnection(inner, stream, fingerprint, localCertificate);
        }
        catch
        {
            await DisposeConnectionAsync(stream, inner, localCertificate).ConfigureAwait(false);
            throw;
        }
    }

    public static async ValueTask<TlsDccTransportConnection> FromAcceptedClientAsync(
        TcpClient client,
        CancellationToken cancellationToken,
        DccCertificateAuthentication? authentication = null)
    {
        var inner = TcpDccTransportConnection.FromAcceptedClient(client);
        X509Certificate2? localCertificate = null;
        SslStream? stream = null;
        byte[]? peerCertificate = null;
        try
        {
            localCertificate = authentication?.OpenLocalCertificate();
            var certificateContext = CreateLocalCertificateContext(localCertificate);
            stream = new SslStream(
                inner.Stream,
                leaveInnerStreamOpen: true,
                (_, certificate, _, _) =>
                {
                    if (certificate is not null) peerCertificate = certificate.GetRawCertData();
                    return true;
                });
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificateContext is null ? ServerCertificate.Value : null,
                ServerCertificateContext = certificateContext,
                ClientCertificateRequired = authentication is not null,
                CertificateChainPolicy = CreatePeerChainPolicy(authentication),
                AllowTlsResume = authentication is null,
                AllowRenegotiation = authentication is null,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, cancellationToken).ConfigureAwait(false);
            var fingerprint = await VerifyPeerCertificateAsync(peerCertificate, authentication, cancellationToken)
                .ConfigureAwait(false);
            return new TlsDccTransportConnection(inner, stream, fingerprint, localCertificate);
        }
        catch
        {
            await DisposeConnectionAsync(stream, inner, localCertificate).ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await DisposeConnectionAsync(_stream, _inner, _localCertificate).ConfigureAwait(false);
    }

    private static async ValueTask DisposeConnectionAsync(
        SslStream? stream,
        IDccTransportConnection? inner,
        X509Certificate2? localCertificate)
    {
        try
        {
            if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            localCertificate?.Dispose();
            if (inner is not null) await inner.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static SslStreamCertificateContext? CreateLocalCertificateContext(
        X509Certificate2? certificate)
    {
        if (certificate is null) return null;

        if (!certificate.HasPrivateKey)
        {
            throw new InvalidOperationException("The local SDCC certificate has no private key.");
        }

        CheckCertificateDates(certificate, "The local SDCC certificate");
        return SslStreamCertificateContext.Create(
            certificate, additionalCertificates: null, offline: true);
    }

    private static X509ChainPolicy? CreatePeerChainPolicy(DccCertificateAuthentication? authentication) =>
        authentication is null ? null : new X509ChainPolicy
        {
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };

    private static async ValueTask<string?> VerifyPeerCertificateAsync(
        byte[]? peerCertificate,
        DccCertificateAuthentication? authentication,
        CancellationToken handshakeCancellationToken)
    {
        if (authentication is null) return Fingerprint(peerCertificate);
        handshakeCancellationToken.ThrowIfCancellationRequested();
        var cancellationToken = authentication.TrustCancellationToken ?? handshakeCancellationToken;
        if (peerCertificate is null)
        {
            throw new InvalidOperationException("The peer did not provide an SDCC certificate.");
        }

        using var certificate = X509CertificateLoader.LoadCertificate(peerCertificate);
        CheckCertificateDates(certificate, "The peer's SDCC certificate");
        var peer = new SdccPeerCertificate(
            certificate.Subject,
            new DateTimeOffset(certificate.NotAfter),
            certificate.GetCertHashString(HashAlgorithmName.SHA256));

        cancellationToken.ThrowIfCancellationRequested();
        if (!await authentication.VerifyPeerAsync(peer, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The peer's SDCC certificate was rejected.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return peer.Sha256Fingerprint;
    }

    private static void CheckCertificateDates(X509Certificate2 certificate, string label)
    {
        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime())
        {
            throw new InvalidOperationException($"{label} is not yet valid.");
        }

        if (now > certificate.NotAfter.ToUniversalTime())
        {
            throw new InvalidOperationException($"{label} has expired.");
        }
    }

    private static string? Fingerprint(byte[]? certificate) => certificate is null
        ? null
        : Convert.ToHexString(SHA256.HashData(certificate));

    private static X509Certificate2 CreateServerCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=clircs secure DCC",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        return X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }
}
