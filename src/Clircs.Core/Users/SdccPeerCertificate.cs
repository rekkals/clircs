using Clircs.Networking;

namespace Clircs.Users;

public sealed record SdccPeerCertificate
{
    public SdccPeerCertificate(string subject, DateTimeOffset validUntil, string sha256Fingerprint)
    {
        ArgumentNullException.ThrowIfNull(subject);
        Subject = subject;
        ValidUntil = validUntil;
        Sha256Fingerprint = TlsCertificateInfo.NormalizeFingerprint(sha256Fingerprint);
    }

    public string Subject { get; }
    public DateTimeOffset ValidUntil { get; }
    public string Sha256Fingerprint { get; }
}
