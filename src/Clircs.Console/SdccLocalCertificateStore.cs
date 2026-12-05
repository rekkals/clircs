using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clircs.Infrastructure;

namespace Clircs.ConsoleClient;

internal sealed class SdccLocalCertificateStore(string dataDirectory)
{
    private const string NoCertificate = "none";
    private static readonly byte[] Entropy = "clircs-sdcc-local-certificate"u8.ToArray();
    private readonly string _path = Path.Combine(dataDirectory, "sdcc-certificate.dat");

    public void Set(string certificatePath, string password)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            certificatePath, password,
            X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidDataException("The SDCC certificate does not contain a private key.");
        }

        var pfx = certificate.Export(X509ContentType.Pfx);
        try
        {
            var protectedPfx = WindowsDataProtection.Protect(pfx, Entropy);
            DurableFileWriter.Shared.WriteText(
                _path, Convert.ToBase64String(protectedPfx), retainBackup: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    public X509Certificate2? Load(
        X509KeyStorageFlags keyStorageFlags = X509KeyStorageFlags.EphemeralKeySet)
    {
        try
        {
            var saved = File.ReadAllText(_path);
            if (saved == NoCertificate) return null;

            var pfx = WindowsDataProtection.Unprotect(Convert.FromBase64String(saved), Entropy);
            try
            {
                var certificate = X509CertificateLoader.LoadPkcs12(
                    pfx, password: null, keyStorageFlags);
                if (certificate.HasPrivateKey) return certificate;

                certificate.Dispose();
                throw new CryptographicException("The saved certificate has no private key.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or FormatException
                or CryptographicException or InvalidOperationException)
        {
            throw new InvalidDataException("The saved SDCC certificate could not be opened.", exception);
        }
    }

    public void Clear() =>
        DurableFileWriter.Shared.WriteText(_path, NoCertificate, retainBackup: false);
}
