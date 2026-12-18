using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AiLocalShare.Core.Crypto;

public sealed class SessionCrypto : IDisposable
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly ECDiffieHellman _ecdh;
    private AesGcm? _txAes;
    private AesGcm? _rxAes;
    private byte[]? _mediaTxKey;
    private byte[]? _mediaRxKey;
    private uint _txDirectionTag;
    private uint _rxDirectionTag;
    private long _txCounter;
    private bool _disposed;

    public bool IsEstablished => _txAes is not null && _rxAes is not null;
    public byte[] LocalPublicKeySpki { get; }

    public SessionCrypto()
    {
        _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        LocalPublicKeySpki = _ecdh.PublicKey.ExportSubjectPublicKeyInfo();
    }

    public void DeriveSessionKeys(
        byte[] remotePublicKeySpki,
        string localDeviceId,
        string remoteDeviceId,
        string sessionSalt)
    {
        using var remoteEcdh = ECDiffieHellman.Create();
        remoteEcdh.ImportSubjectPublicKeyInfo(remotePublicKeySpki, out _);

        var sharedSecret = _ecdh.DeriveKeyFromHash(remoteEcdh.PublicKey, HashAlgorithmName.SHA256);
        var saltBytes = Encoding.UTF8.GetBytes(sessionSalt);

        // Lexicographic ordering guarantees both peers derive matching TX/RX keys
        int cmp = string.CompareOrdinal(localDeviceId, remoteDeviceId);
        bool localIsLow = cmp <= 0;

        string lowId = localIsLow ? localDeviceId : remoteDeviceId;
        string highId = localIsLow ? remoteDeviceId : localDeviceId;

        byte[] lowToHighKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret,
            KeySize,
            saltBytes,
            Encoding.UTF8.GetBytes($"AiLocalShare:L2H:{lowId}->{highId}"));

        byte[] highToLowKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret,
            KeySize,
            saltBytes,
            Encoding.UTF8.GetBytes($"AiLocalShare:H2L:{highId}->{lowId}"));

        byte[] txKey = localIsLow ? lowToHighKey : highToLowKey;
        byte[] rxKey = localIsLow ? highToLowKey : lowToHighKey;

        _txDirectionTag = localIsLow ? 0x4C324801u : 0x48324C02u;
        _rxDirectionTag = localIsLow ? 0x48324C02u : 0x4C324801u;

        _txAes?.Dispose();
        _rxAes?.Dispose();
        _txAes = new AesGcm(txKey, TagSize);
        _rxAes = new AesGcm(rxKey, TagSize);
        _txCounter = 0;

        byte[] mediaL2H = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret,
            KeySize,
            saltBytes,
            Encoding.UTF8.GetBytes($"AiLocalShare:MediaL2H:{lowId}->{highId}"));

        byte[] mediaH2L = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret,
            KeySize,
            saltBytes,
            Encoding.UTF8.GetBytes($"AiLocalShare:MediaH2L:{highId}->{lowId}"));

        if (_mediaTxKey is not null) CryptographicOperations.ZeroMemory(_mediaTxKey);
        if (_mediaRxKey is not null) CryptographicOperations.ZeroMemory(_mediaRxKey);
        _mediaTxKey = localIsLow ? mediaL2H : mediaH2L;
        _mediaRxKey = localIsLow ? mediaH2L : mediaL2H;

        CryptographicOperations.ZeroMemory(sharedSecret);
        CryptographicOperations.ZeroMemory(lowToHighKey);
        CryptographicOperations.ZeroMemory(highToLowKey);
    }

    public MediaPacketCrypto? CreateMediaCrypto()
    {
        if (_mediaTxKey is null || _mediaRxKey is null || _disposed)
            return null;
        return new MediaPacketCrypto(_mediaTxKey, _mediaRxKey, _txDirectionTag ^ 0x4D454400u, _rxDirectionTag ^ 0x4D454400u);
    }

    /// <summary>
    /// Encrypts plaintext into: [8-byte counter][16-byte tag][ciphertext].
    /// </summary>
    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_txAes is null)
            throw new InvalidOperationException("Session keys not derived.");

        long counter = Interlocked.Increment(ref _txCounter);
        Span<byte> nonce = stackalloc byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce[..4], _txDirectionTag);
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], counter);

        var output = new byte[8 + TagSize + plaintext.Length];
        BinaryPrimitives.WriteInt64BigEndian(output.AsSpan(0, 8), counter);
        var tagSpan = output.AsSpan(8, TagSize);
        var cipherSpan = output.AsSpan(8 + TagSize);

        _txAes.Encrypt(nonce, plaintext, cipherSpan, tagSpan, aad);
        return output;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> encryptedPacket, ReadOnlySpan<byte> aad = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rxAes is null)
            throw new InvalidOperationException("Session keys not derived.");
        if (encryptedPacket.Length < 8 + TagSize)
            throw new CryptographicException("Encrypted packet too short.");

        long counter = BinaryPrimitives.ReadInt64BigEndian(encryptedPacket[..8]);
        Span<byte> nonce = stackalloc byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce[..4], _rxDirectionTag);
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], counter);

        var tagSpan = encryptedPacket.Slice(8, TagSize);
        var cipherSpan = encryptedPacket[(8 + TagSize)..];
        var plaintext = new byte[cipherSpan.Length];

        _rxAes.Decrypt(nonce, cipherSpan, tagSpan, plaintext, aad);
        return plaintext;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _txAes?.Dispose();
        _rxAes?.Dispose();
        if (_mediaTxKey is not null) CryptographicOperations.ZeroMemory(_mediaTxKey);
        if (_mediaRxKey is not null) CryptographicOperations.ZeroMemory(_mediaRxKey);
        _ecdh.Dispose();
    }
}

/// <summary>
/// Thread-safe AES-256-GCM context dedicated to real-time media packets (UDP/TCP)
/// so media encryption does not contend with control/file frame counters.
/// </summary>
public sealed class MediaPacketCrypto : IDisposable
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly AesGcm _txAes;
    private readonly AesGcm _rxAes;
    private readonly uint _txTag;
    private readonly uint _rxTag;
    private readonly object _txLock = new();
    private readonly object _rxLock = new();
    private long _txCounter;
    private bool _disposed;

    internal MediaPacketCrypto(byte[] txKey, byte[] rxKey, uint txTag, uint rxTag)
    {
        _txAes = new AesGcm(txKey, TagSize);
        _rxAes = new AesGcm(rxKey, TagSize);
        _txTag = txTag;
        _rxTag = rxTag;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long counter = Interlocked.Increment(ref _txCounter);
        Span<byte> nonce = stackalloc byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce[..4], _txTag);
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], counter);

        var output = new byte[8 + TagSize + plaintext.Length];
        BinaryPrimitives.WriteInt64BigEndian(output.AsSpan(0, 8), counter);
        lock (_txLock)
        {
            _txAes.Encrypt(nonce, plaintext, output.AsSpan(8 + TagSize), output.AsSpan(8, TagSize), aad);
        }
        return output;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> aad = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (encrypted.Length < 8 + TagSize)
            throw new CryptographicException("Encrypted media packet too short.");

        long counter = BinaryPrimitives.ReadInt64BigEndian(encrypted[..8]);
        Span<byte> nonce = stackalloc byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce[..4], _rxTag);
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], counter);

        var plaintext = new byte[encrypted.Length - (8 + TagSize)];
        lock (_rxLock)
        {
            _rxAes.Decrypt(nonce, encrypted[(8 + TagSize)..], encrypted.Slice(8, TagSize), plaintext, aad);
        }
        return plaintext;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _txAes.Dispose();
        _rxAes.Dispose();
    }
}

public static class Crc32Helper
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        const uint poly = 0xEDB88320u;
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (poly ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
