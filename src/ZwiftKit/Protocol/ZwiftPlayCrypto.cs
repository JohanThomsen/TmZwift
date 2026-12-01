using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace ZwiftKit.Protocol;

/// <summary>
/// Zwift Play session encryption, per community reverse engineering
/// (https://www.makinolo.com/blog/2023/10/08/connecting-to-zwift-play-controllers/,
///  https://github.com/ajchellew/zwiftplay):
///
///   handshake  app → device (SyncRx):   "RideOn" 01 02 + app public key (64 bytes, X‖Y)
///              device → app (SyncTx):   "RideOn" xx xx + device public key (64 bytes)
///   ECDH       P-256 → 32-byte shared secret
///   HKDF       SHA-256, 36 bytes, salt = devicePub64 ‖ appPub64, info = (see options)
///              key = first 32 bytes, nonce prefix = last 4 bytes
///   cipher     AES-256-CCM, 4-byte tag, 8-byte nonce = prefix ‖ counter
///   packet     counter (uint32 LE) ‖ ciphertext ‖ tag (4)
///
/// Unconfirmed details are exposed in <see cref="ZwiftPlayCryptoOptions"/> so they can be
/// tuned against real hardware without code changes.
/// </summary>
public static class ZwiftPlayCrypto
{
    public const int PublicKeyLength = 64;
    public const int TagLength = 4;
    public const int CounterLength = 4;

    public static readonly byte[] AppHelloHeader = { 0x01, 0x02 };
    public static readonly byte[] DeviceHelloHeader = { 0x01, 0x01 }; // observed variants: 01 01, 00 09, 01 03

    public static byte[] CreateHello(ReadOnlySpan<byte> header, ReadOnlySpan<byte> publicKey64) =>
        Bytes.Concat(ZwiftHubProtocol.RideOn, header.ToArray(), publicKey64.ToArray());

    /// <summary>Parses "RideOn" + 2-byte header [+ 64-byte public key].</summary>
    public static bool TryParseHello(ReadOnlySpan<byte> data, out byte[] header, out byte[]? publicKey64)
    {
        header = Array.Empty<byte>(); publicKey64 = null;
        if (!ZwiftHubProtocol.IsRideOn(data)) return false;
        var rest = data[ZwiftHubProtocol.RideOn.Length..];
        if (rest.Length >= 2) header = rest[..2].ToArray();
        if (rest.Length >= 2 + PublicKeyLength) publicKey64 = rest.Slice(2, PublicKeyLength).ToArray();
        return true;
    }

    public static ZwiftPlayCipher DeriveCipher(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> devicePublicKey64,
        ReadOnlySpan<byte> appPublicKey64, ZwiftPlayCryptoOptions? options = null)
    {
        options ??= ZwiftPlayCryptoOptions.Default;
        byte[] salt = options.SaltIncludesPointPrefix
            ? Bytes.Concat(new byte[] { 0x04 }, devicePublicKey64.ToArray(), new byte[] { 0x04 }, appPublicKey64.ToArray())
            : Bytes.Concat(devicePublicKey64.ToArray(), appPublicKey64.ToArray());
        byte[] okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret.ToArray(), 36, salt, options.HkdfInfo);
        return new ZwiftPlayCipher(okm[..32], okm[32..36]);
    }
}

public sealed class ZwiftPlayCryptoOptions
{
    public static readonly ZwiftPlayCryptoOptions Default = new();

    /// <summary>HKDF info. Makinolo doesn't mention one (empty); one Python attempt used "handshake data".</summary>
    public byte[] HkdfInfo { get; init; } = Array.Empty<byte>();

    /// <summary>Whether the salt keys include the 0x04 uncompressed-point prefix (65 bytes each). Unconfirmed.</summary>
    public bool SaltIncludesPointPrefix { get; init; }
}

/// <summary>AES-256-CCM packet cipher. Each side owns one instance; the send counter increments per packet.</summary>
public sealed class ZwiftPlayCipher : IDisposable
{
    readonly AesCcm _aes;
    readonly byte[] _noncePrefix;
    uint _sendCounter;

    public ZwiftPlayCipher(byte[] key, byte[] noncePrefix)
    {
        _aes = new AesCcm(key);
        _noncePrefix = noncePrefix;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        var packet = new byte[ZwiftPlayCrypto.CounterLength + plaintext.Length + ZwiftPlayCrypto.TagLength];
        var counter = packet.AsSpan(0, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(counter, _sendCounter++);
        _aes.Encrypt(Nonce(counter), plaintext, packet.AsSpan(4, plaintext.Length), packet.AsSpan(4 + plaintext.Length));
        return packet;
    }

    public bool TryDecrypt(ReadOnlySpan<byte> packet, out byte[] plaintext)
    {
        plaintext = Array.Empty<byte>();
        if (packet.Length < ZwiftPlayCrypto.CounterLength + ZwiftPlayCrypto.TagLength) return false;
        var counter = packet[..4];
        var cipher = packet[4..^4];
        var result = new byte[cipher.Length];
        try { _aes.Decrypt(Nonce(counter), cipher, packet[^4..], result); }
        catch (CryptographicException) { return false; }
        plaintext = result;
        return true;
    }

    byte[] Nonce(ReadOnlySpan<byte> counter) => Bytes.Concat(_noncePrefix, counter.ToArray());

    public void Dispose() => _aes.Dispose();
}

/// <summary>
/// A P-256 key pair that can produce the raw ECDH shared secret. .NET 7 only exposes hashed
/// ECDH output, but HKDF needs the raw secret, so the point multiplication is done here.
/// (.NET 8+ could use ECDiffieHellman.DeriveRawSecretAgreement instead.)
/// Not constant-time — fine for talking to a local controller, not for anything secret.
/// </summary>
public sealed class P256KeyPair : IDisposable
{
    static readonly BigInteger P = Hex("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
    static readonly BigInteger A = P - 3;
    static readonly BigInteger B = Hex("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");

    readonly ECDiffieHellman _ecdh;
    readonly BigInteger _d;

    public P256KeyPair()
    {
        _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = _ecdh.ExportParameters(includePrivateParameters: true);
        _d = new BigInteger(p.D, isUnsigned: true, isBigEndian: true);
        PublicKey64 = Bytes.Concat(p.Q.X!, p.Q.Y!);
    }

    /// <summary>Uncompressed public key without the 0x04 prefix: X (32) ‖ Y (32).</summary>
    public byte[] PublicKey64 { get; }

    /// <summary>The .NET key, e.g. for cross-checking with DeriveKeyFromHash.</summary>
    public ECDiffieHellman Ecdh => _ecdh;

    /// <summary>Raw ECDH shared secret: the X coordinate of d·Q, 32 bytes big-endian.</summary>
    public byte[] DeriveSharedSecret(ReadOnlySpan<byte> peerPublicKey64)
    {
        if (peerPublicKey64.Length != 64) throw new ArgumentException("Expected a 64-byte public key.");
        var x = new BigInteger(peerPublicKey64[..32], isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(peerPublicKey64[32..], isUnsigned: true, isBigEndian: true);
        if (Mod(y * y - (x * x * x + A * x + B)) != 0) throw new CryptographicException("Peer public key is not on P-256.");

        var r = Multiply(_d, (x, y)) ?? throw new CryptographicException("Shared secret is the point at infinity.");
        var bytes = r.X.ToByteArray(isUnsigned: true, isBigEndian: true);
        var result = new byte[32];
        bytes.CopyTo(result, 32 - bytes.Length);
        return result;
    }

    static (BigInteger X, BigInteger Y)? Multiply(BigInteger k, (BigInteger X, BigInteger Y) point)
    {
        (BigInteger X, BigInteger Y)? result = null, addend = point;
        while (k > 0)
        {
            if (!k.IsEven) result = Add(result, addend);
            addend = Add(addend, addend);
            k >>= 1;
        }
        return result;
    }

    static (BigInteger X, BigInteger Y)? Add((BigInteger X, BigInteger Y)? p1, (BigInteger X, BigInteger Y)? p2)
    {
        if (p1 is not { } a) return p2;
        if (p2 is not { } b) return p1;
        BigInteger lambda;
        if (a.X == b.X)
        {
            if (Mod(a.Y + b.Y) == 0) return null; // P + (-P)
            lambda = Mod((3 * a.X * a.X + A) * Inverse(2 * a.Y));
        }
        else
        {
            lambda = Mod((b.Y - a.Y) * Inverse(b.X - a.X));
        }
        var x = Mod(lambda * lambda - a.X - b.X);
        return (x, Mod(lambda * (a.X - x) - a.Y));
    }

    static BigInteger Inverse(BigInteger v) => BigInteger.ModPow(Mod(v), P - 2, P);
    static BigInteger Mod(BigInteger v) { var r = v % P; return r.Sign < 0 ? r + P : r; }
    static BigInteger Hex(string h) => BigInteger.Parse("0" + h, System.Globalization.NumberStyles.HexNumber);

    public void Dispose() => _ecdh.Dispose();
}

internal static class Bytes
{
    public static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int i = 0;
        foreach (var p in parts) { p.CopyTo(result, i); i += p.Length; }
        return result;
    }
}
