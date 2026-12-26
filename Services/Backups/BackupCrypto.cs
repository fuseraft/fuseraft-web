using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace fuseraft.Web.Services.Backups;

/// <summary>Why a backup can't be read or restored, in words an admin can act on.</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>What a backup file says about itself before it's decrypted: harmless facts, authenticated with its contents.</summary>
public sealed record BackupHeader(string Product, string WebVersion, DateTimeOffset Created, string Kdf, int Iterations,
    string Salt, int Chunk, string NoncePrefix);

/// <summary>
/// A backup file: <c>FCBACKUP</c>, a format byte, a JSON header, then the contents in chunks sealed with AES-256-GCM
/// under a key derived from a passphrase (PBKDF2-SHA256). Each chunk's nonce carries its number and whether it's the
/// last, and every chunk authenticates the header, so a changed, reordered, cut short or extended file fails to read.
/// </summary>
public static class BackupCrypto
{
    private static readonly byte[] Magic = "FCBACKUP"u8.ToArray();
    private const byte FormatVersion = 1;
    public const int DefaultIterations = 600_000;
    public const int MinPassphraseLength = 12;
    private const int ChunkSize = 1024 * 1024;
    private const int TagSize = 16;

    /// <summary>Tests lower this; a real backup always uses <see cref="DefaultIterations"/>.</summary>
    internal static int Iterations { get; set; } = DefaultIterations;

    /// <summary>What's wrong with <paramref name="passphrase"/> as a backup's, or null.</summary>
    public static string? PassphraseProblem(string? passphrase) =>
        string.IsNullOrEmpty(passphrase) || passphrase.Length < MinPassphraseLength
            ? $"Use a passphrase of at least {MinPassphraseLength} characters. Without it the backup can't be restored, so keep it somewhere safe."
            : null;

    /// <summary>A stream that encrypts what's written to it into <paramref name="output"/>; dispose it to finish the file.</summary>
    public static Stream Encrypt(Stream output, string passphrase, string webVersion)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var header = new BackupHeader("fuseraft Command", webVersion, DateTimeOffset.UtcNow, "PBKDF2-SHA256", Iterations,
            Convert.ToBase64String(salt), ChunkSize, Convert.ToBase64String(RandomNumberGenerator.GetBytes(7)));
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header);
        output.Write(Magic);
        output.WriteByte(FormatVersion);
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, headerBytes.Length);
        output.Write(len);
        output.Write(headerBytes);
        return new SealingStream(output, Key(passphrase, header), Convert.FromBase64String(header.NoncePrefix), headerBytes);
    }

    /// <summary>Reads a backup's header without its passphrase; throws <see cref="BackupException"/> if it isn't a backup.</summary>
    public static (BackupHeader Header, byte[] Raw) ReadHeader(Stream input)
    {
        Span<byte> magic = stackalloc byte[8];
        if (input.ReadAtLeast(magic, 8, throwOnEndOfStream: false) < 8 || !magic.SequenceEqual(Magic))
            throw new BackupException("That isn't a fuseraft Command backup.");
        var version = input.ReadByte();
        if (version != FormatVersion)
            throw new BackupException($"That backup is in format {version}, which this fuseraft Command can't read. Restore it on a newer one.");
        Span<byte> len = stackalloc byte[4];
        input.ReadExactly(len);
        var length = BinaryPrimitives.ReadInt32BigEndian(len);
        if (length is <= 0 or > 64 * 1024) throw new BackupException("That backup's header is damaged.");
        var raw = new byte[length];
        input.ReadExactly(raw);
        try
        {
            var header = JsonSerializer.Deserialize<BackupHeader>(raw) ?? throw new BackupException("That backup's header is damaged.");
            if (header.Kdf != "PBKDF2-SHA256" || header.Iterations > 10_000_000 || header.Iterations < 100_000 && header.Iterations != Iterations
                || header.Chunk is <= 0 or > 16 * 1024 * 1024)
                throw new BackupException("That backup's header asks for settings this server won't use.");
            return (header, raw);
        }
        catch (JsonException) { throw new BackupException("That backup's header is damaged."); }
    }

    /// <summary>A stream of a backup's decrypted contents; a wrong passphrase or damaged file throws <see cref="BackupException"/>.</summary>
    public static Stream Decrypt(Stream input, string passphrase)
    {
        var (header, raw) = ReadHeader(input);
        return new OpeningStream(input, Key(passphrase, header), Convert.FromBase64String(header.NoncePrefix), raw, header.Chunk);
    }

    private static byte[] Key(string passphrase, BackupHeader header) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), Convert.FromBase64String(header.Salt), header.Iterations,
            HashAlgorithmName.SHA256, 32);

    private static byte[] Nonce(byte[] prefix, uint counter, bool last)
    {
        var nonce = new byte[12];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(7), counter);
        nonce[11] = last ? (byte)1 : (byte)0;
        return nonce;
    }

    /// <summary>Buffers a chunk, seals it, writes <c>length | ciphertext | tag</c>; the last chunk is sealed on dispose.</summary>
    private sealed class SealingStream(Stream output, byte[] key, byte[] prefix, byte[] aad) : Stream
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private readonly byte[] _buffer = new byte[ChunkSize];
        private int _filled;
        private uint _counter;
        private bool _done;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                // A full buffer is sealed only once more data arrives, so the true last chunk is always the one marked last.
                if (_filled == ChunkSize) Seal(last: false);
                var n = Math.Min(data.Length, ChunkSize - _filled);
                data[..n].CopyTo(_buffer.AsSpan(_filled));
                _filled += n;
                data = data[n..];
            }
        }

        private void Seal(bool last)
        {
            var cipher = new byte[_filled];
            var tag = new byte[TagSize];
            _aes.Encrypt(Nonce(prefix, _counter++, last), _buffer.AsSpan(0, _filled), cipher, tag, aad);
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(len, _filled);
            output.Write(len);
            output.Write(cipher);
            output.Write(tag);
            _filled = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_done)
            {
                _done = true;
                Seal(last: true);
                output.Flush();
                _aes.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_done;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Reads and opens one chunk at a time; anything after the last chunk, or a missing last chunk, is an error.</summary>
    private sealed class OpeningStream(Stream input, byte[] key, byte[] prefix, byte[] aad, int chunk) : Stream
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private byte[] _plain = [];
        private int _pos;
        private uint _counter;
        private bool _ended;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            while (_pos == _plain.Length)
            {
                if (_ended) return 0;
                Next();
            }
            var n = Math.Min(destination.Length, _plain.Length - _pos);
            _plain.AsSpan(_pos, n).CopyTo(destination);
            _pos += n;
            return n;
        }

        private void Next()
        {
            Span<byte> len = stackalloc byte[4];
            if (input.ReadAtLeast(len, 4, throwOnEndOfStream: false) < 4)
                throw new BackupException("That backup is cut short: it ends before its last part.");
            var length = BinaryPrimitives.ReadInt32BigEndian(len);
            if (length < 0 || length > chunk) throw new BackupException("That backup is damaged.");
            var cipher = new byte[length];
            var tag = new byte[TagSize];
            if (input.ReadAtLeast(cipher, length, throwOnEndOfStream: false) < length || input.ReadAtLeast(tag, TagSize, throwOnEndOfStream: false) < TagSize)
                throw new BackupException("That backup is cut short.");
            var plain = new byte[length];
            // The last chunk may be any length, so try "more to come" and then "last".
            if (TryOpen(cipher, tag, plain, last: false)) { }
            else if (TryOpen(cipher, tag, plain, last: true))
            {
                _ended = true;
                if (input.ReadByte() != -1) throw new BackupException("That backup has data after its end; it may have been changed.");
            }
            else
                throw new BackupException(_counter == 0
                    ? "Wrong passphrase, or the backup is damaged."
                    : "That backup is damaged or has been changed.");
            _counter++;
            _plain = plain;
            _pos = 0;
        }

        private bool TryOpen(byte[] cipher, byte[] tag, byte[] plain, bool last)
        {
            try
            {
                _aes.Decrypt(Nonce(prefix, _counter, last), cipher, tag, plain, aad);
                return true;
            }
            catch (AuthenticationTagMismatchException) { return false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _aes.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
