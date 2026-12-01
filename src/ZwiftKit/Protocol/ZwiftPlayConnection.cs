namespace ZwiftKit.Protocol;

/// <summary>
/// App-side protocol logic for ONE Zwift Play controller, independent of the Bluetooth stack.
/// A real BLE implementation does only the I/O:
///
///   subscribe ZwiftSyncTx (indicate) and ZwiftAsyncNotify (notify)
///   write  connection.CreateHandshake()  to ZwiftSyncRx
///   on SyncTx indication  → connection.OnSyncTx(...)
///   on Async notification → connection.OnAsync(...)
///
/// Decoded button/paddle events come out of the <see cref="PlayStatusTracker"/> you pass in.
/// The simulator uses this exact class, so this code path is already exercised.
/// </summary>
public sealed class ZwiftPlayConnection : IDisposable
{
    readonly PlayStatusTracker _tracker;
    readonly ZwiftPlayCryptoOptions _options;
    readonly P256KeyPair? _keys;
    ZwiftPlayCipher? _cipher;

    /// <param name="encrypted">
    /// false: send a bare "RideOn" and read plaintext (what BikeControl does; may not work on
    /// newer, locked firmware). true: full ECDH handshake and AES-CCM decryption (what Zwift does).
    /// </param>
    public ZwiftPlayConnection(PlayStatusTracker tracker, bool encrypted, ZwiftPlayCryptoOptions? options = null)
    {
        _tracker = tracker;
        _options = options ?? ZwiftPlayCryptoOptions.Default;
        if (encrypted) _keys = new P256KeyPair();
    }

    public bool Encrypted => _keys is not null;
    public bool IsReady { get; private set; }

    /// <summary>Plaintext messages that weren't keypad status (idle, battery, unknown), after decryption.</summary>
    public event EventHandler<byte[]>? OtherMessage;

    public byte[] CreateHandshake() => _keys is null
        ? ZwiftHubProtocol.RideOn.ToArray()
        : ZwiftPlayCrypto.CreateHello(ZwiftPlayCrypto.AppHelloHeader, _keys.PublicKey64);

    public void OnSyncTx(ReadOnlySpan<byte> data)
    {
        if (!ZwiftPlayCrypto.TryParseHello(data, out _, out var devicePublicKey)) return;
        if (_keys is not null)
        {
            if (devicePublicKey is null) throw new InvalidOperationException("Controller answered without a public key; it may not support (or expect) encryption.");
            _cipher?.Dispose();
            _cipher = ZwiftPlayCrypto.DeriveCipher(_keys.DeriveSharedSecret(devicePublicKey), devicePublicKey, _keys.PublicKey64, _options);
        }
        IsReady = true;
    }

    /// <returns>False if the packet couldn't be decrypted.</returns>
    public bool OnAsync(TimeSpan timestamp, ReadOnlySpan<byte> data)
    {
        byte[] plaintext;
        if (_cipher is not null)
        {
            if (!_cipher.TryDecrypt(data, out plaintext)) return false;
        }
        else plaintext = data.ToArray();

        if (!_tracker.Process(timestamp, plaintext)) OtherMessage?.Invoke(this, plaintext);
        return true;
    }

    public void Dispose()
    {
        _cipher?.Dispose();
        _keys?.Dispose();
    }
}
