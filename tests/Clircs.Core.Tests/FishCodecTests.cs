using Clircs.Infrastructure;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Clircs.Core.Tests;

internal static class FishCodecTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("FiSH CBC matches the reference wire format", CbcMatchesReference);
        suite.Add("FiSH ECB matches the reference wire format", EcbMatchesReference);
    }

    private static void CbcMatchesReference()
    {
        // Eric Young's CBC vector with the IV prepended in FiSH wire format.
        var key = Convert.FromHexString("0123456789ABCDEFF0E1D2C3B4A59687");
        const string plaintext = "7654321 Now is the time for ";
        const string reference = "+OK */ty6mHZUMhBrd7TWMAbe5gWxVuJ0A5eTWN655xVGFtlZ8WUr1f+SzA==";

        Assert.True(FishCodec.TryDecryptCbc(reference, key, out var decoded));
        Assert.Equal(plaintext, decoded);

        var outgoing = FishCodec.EncryptCbc(plaintext, key);
        Assert.True(outgoing.StartsWith("+OK *", StringComparison.Ordinal));

        var frame = Convert.FromBase64String(outgoing[5..]);
        Assert.Equal(40, frame.Length);

        var cipher = CipherUtilities.GetCipher("Blowfish/CBC/NoPadding");
        cipher.Init(false, new ParametersWithIV(new KeyParameter(key), frame.AsSpan(0, 8)));
        var padded = cipher.DoFinal(frame, 8, frame.Length - 8);

        Assert.True(
            padded.AsSpan().SequenceEqual("7654321 Now is the time for \0\0\0\0"u8),
            "The outgoing CBC frame should decrypt to the zero-padded reference text.");
    }

    private static void EcbMatchesReference()
    {
        // OpenSSL's BLOWFISH vector encoded with FiSH's right-word-first alphabet.
        var key = "abcdefghijklmnopqrstuvwxyz"u8;
        const string plaintext = "BLOWFISH";
        const string reference = "+OK 16U2O1Y1HhM.";

        Assert.Equal(reference, FishCodec.EncryptEcb(plaintext, key));
        Assert.True(FishCodec.TryDecryptEcb(reference, key, out var decoded));
        Assert.Equal(plaintext, decoded);
    }
}
