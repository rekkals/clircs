using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Clircs.Protocol;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Clircs.Infrastructure;

public static class FishCodec
{
    private const int BlockSize = 8;
    private const int EcbEncodedWordSize = 6;
    private const int EcbEncodedBlockSize = 2 * EcbEncodedWordSize;
    private const string EcbPrefix = "+OK ";
    private const string CbcPrefix = EcbPrefix + "*";
    private const string EcbAlphabet = "./0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

    public static string EncryptCbc(string text, ReadOnlySpan<byte> key)
    {
        var padded = PreparePlaintext(text, key);
        var frame = new byte[BlockSize + padded.Length];
        var iv = frame.AsSpan(0, BlockSize);
        RandomNumberGenerator.Fill(iv);

        var cipher = new CbcBlockCipher(new BlowfishEngine());
        cipher.Init(true, new ParametersWithIV(new KeyParameter(key), iv));
        TransformBlocks(cipher, padded, frame.AsSpan(BlockSize));

        return CbcPrefix + Convert.ToBase64String(frame);
    }

    public static bool TryDecryptCbc(string message, ReadOnlySpan<byte> key, out string text)
    {
        text = string.Empty;
        if (!message.StartsWith(CbcPrefix, StringComparison.Ordinal) || !IsSupportedKeyLength(key.Length))
        {
            return false;
        }

        var encoded = message.AsSpan(CbcPrefix.Length);
        var frame = new byte[encoded.Length];
        if (!Convert.TryFromBase64Chars(encoded, frame, out var frameLength) ||
            frameLength < 2 * BlockSize ||
            frameLength % BlockSize != 0)
        {
            return false;
        }

        var iv = frame.AsSpan(0, BlockSize);
        var ciphertext = frame.AsSpan(BlockSize, frameLength - BlockSize);
        var padded = new byte[ciphertext.Length];

        var cipher = new CbcBlockCipher(new BlowfishEngine());
        cipher.Init(false, new ParametersWithIV(new KeyParameter(key), iv));
        TransformBlocks(cipher, ciphertext, padded);

        return TryDecodePlaintext(padded, out text);
    }

    public static string EncryptEcb(string text, ReadOnlySpan<byte> key)
    {
        var padded = PreparePlaintext(text, key);
        var ciphertext = new byte[padded.Length];

        var cipher = new BlowfishEngine();
        cipher.Init(true, new KeyParameter(key));
        TransformBlocks(cipher, padded, ciphertext);

        var blockCount = ciphertext.Length / BlockSize;
        var encoded = new char[checked(blockCount * EcbEncodedBlockSize)];
        for (var index = 0; index < blockCount; index++)
        {
            var block = ciphertext.AsSpan(index * BlockSize, BlockSize);
            var encodedBlock = encoded.AsSpan(index * EcbEncodedBlockSize, EcbEncodedBlockSize);
            var left = BinaryPrimitives.ReadUInt32BigEndian(block);
            var right = BinaryPrimitives.ReadUInt32BigEndian(block[sizeof(uint)..]);

            EncodeEcbWord(right, encodedBlock[..EcbEncodedWordSize]);
            EncodeEcbWord(left, encodedBlock[EcbEncodedWordSize..]);
        }

        return EcbPrefix + new string(encoded);
    }

    public static bool TryDecryptEcb(string message, ReadOnlySpan<byte> key, out string text)
    {
        text = string.Empty;
        if (!message.StartsWith(EcbPrefix, StringComparison.Ordinal) || !IsSupportedKeyLength(key.Length))
        {
            return false;
        }

        var encoded = message.AsSpan(EcbPrefix.Length);
        if (encoded.IsEmpty || encoded[0] == '*' || encoded.Length % EcbEncodedBlockSize != 0)
        {
            return false;
        }

        var blockCount = encoded.Length / EcbEncodedBlockSize;
        var ciphertext = new byte[blockCount * BlockSize];
        for (var index = 0; index < blockCount; index++)
        {
            var encodedBlock = encoded.Slice(index * EcbEncodedBlockSize, EcbEncodedBlockSize);
            if (!TryDecodeEcbWord(encodedBlock[..EcbEncodedWordSize], out var right) ||
                !TryDecodeEcbWord(encodedBlock[EcbEncodedWordSize..], out var left))
            {
                return false;
            }

            var block = ciphertext.AsSpan(index * BlockSize, BlockSize);
            BinaryPrimitives.WriteUInt32BigEndian(block, left);
            BinaryPrimitives.WriteUInt32BigEndian(block[sizeof(uint)..], right);
        }

        var padded = new byte[ciphertext.Length];
        var cipher = new BlowfishEngine();
        cipher.Init(false, new KeyParameter(key));
        TransformBlocks(cipher, ciphertext, padded);

        return TryDecodePlaintext(padded, out text);
    }

    private static byte[] PreparePlaintext(string text, ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0)
        {
            throw new ArgumentException("FiSH requires nonempty IRC message text.", nameof(text));
        }

        if (!IsSupportedKeyLength(key.Length))
        {
            throw new ArgumentException("The FiSH key must be 4–56 bytes.", nameof(key));
        }

        var byteCount = Encoding.UTF8.GetByteCount(text);
        var paddedLength = checked((byteCount + BlockSize - 1) / BlockSize * BlockSize);
        var padded = new byte[paddedLength];
        Encoding.UTF8.GetBytes(text.AsSpan(), padded.AsSpan());
        return padded;
    }

    private static bool TryDecodePlaintext(ReadOnlySpan<byte> padded, out string text)
    {
        text = string.Empty;
        var textLength = padded.Length;
        while (textLength > 0 && padded[textLength - 1] == 0)
        {
            textLength--;
        }

        var plaintext = padded[..textLength];
        if (plaintext.IsEmpty || plaintext.IndexOfAny((byte)0, (byte)'\r', (byte)'\n') >= 0)
        {
            return false;
        }

        text = IrcTextEncoding.Decode(plaintext);
        return true;
    }

    public static int MaximumPlaintextBytes(FishMode mode, int maximumWireBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumWireBytes);

        var blocks = mode switch
        {
            // CBC uses padded Base64 and spends one block on the IV.
            FishMode.Cbc => ((maximumWireBytes - CbcPrefix.Length) / 4 * 3) / BlockSize - 1,
            FishMode.Ecb => (maximumWireBytes - EcbPrefix.Length) / EcbEncodedBlockSize,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        return Math.Max(0, blocks) * BlockSize;
    }

    internal static bool IsSupportedKeyLength(int length) => length is >= 4 and <= 56;

    private static void TransformBlocks(IBlockCipher cipher, ReadOnlySpan<byte> input, Span<byte> output)
    {
        for (var offset = 0; offset < input.Length; offset += BlockSize)
        {
            cipher.ProcessBlock(input.Slice(offset, BlockSize), output.Slice(offset, BlockSize));
        }
    }

    private static void EncodeEcbWord(uint word, Span<char> encoded)
    {
        for (var index = 0; index < encoded.Length; index++)
        {
            encoded[index] = EcbAlphabet[(int)(word & 63)];
            word >>= 6;
        }
    }

    private static bool TryDecodeEcbWord(ReadOnlySpan<char> encoded, out uint word)
    {
        word = 0;
        for (var index = 0; index < encoded.Length; index++)
        {
            var digit = EcbAlphabet.IndexOf(encoded[index]);

            // Only two bits remain in the final character of a 32-bit word.
            if (digit < 0 || (index == EcbEncodedWordSize - 1 && digit > 3))
            {
                return false;
            }

            word |= (uint)digit << (6 * index);
        }

        return true;
    }
}
