using RPM.Core.Metadata;
using RPM.Core.Models;

namespace RPM.Core.Tests;

/// <summary>
/// Reading tags and art through a <see cref="TagLib.File.IFileAbstraction"/> instead of a path. A server
/// reads files that are not on its disk this way, for example over HTTP range requests. The answers must
/// be the same as from the path.
/// </summary>
public class TagReaderAbstractionTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xD9];

    private readonly string _root;

    public TagReaderAbstractionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"tagabs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>A few silent MPEG-1 Layer III frames, enough for TagLib to accept the file.</summary>
    private static byte[] MinimalMp3()
    {
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x00;
        return [.. Enumerable.Repeat(frame, 40).SelectMany(f => f)];
    }

    /// <summary>A FLAC stream with only a STREAMINFO block: 44.1 kHz, stereo, 16 bit, 10 seconds.</summary>
    private static byte[] MinimalFlac()
    {
        var info = new byte[34];
        info[0] = 0x10; info[1] = 0x00; // min block size 4096
        info[2] = 0x10; info[3] = 0x00; // max block size 4096
        // Sample rate (20 bits), channels - 1 (3 bits), bits per sample - 1 (5 bits), total samples (36 bits).
        ulong packed = (44100UL << 44) | (1UL << 41) | (15UL << 36) | 441000UL;
        for (int i = 0; i < 8; i++)
            info[10 + i] = (byte)(packed >> (56 - 8 * i));
        byte[] header = [0x80, 0, 0, 34]; // last block, type 0 (STREAMINFO), length 34
        return [.. "fLaC"u8.ToArray(), .. header, .. info];
    }

    private string Tagged(string name, byte[] audio)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, audio);
        TagReader.WriteAll(path, new TrackInfo
        {
            FilePath = path,
            Extension = Path.GetExtension(name),
            Title = "Halo",
            Artist = "Depeche Mode",
            AlbumArtist = "Depeche Mode",
            Album = "Violator",
            TrackNumber = 3,
            TrackCount = 12,
            DiscNumber = 1,
            DiscCount = 2,
            Year = 1979,
            Genre = "Synth-pop",
            RpmId = "5f0c1d2e-3a4b-4c5d-8e6f-708192a3b4c5",
            PendingArt = Jpeg,
            PendingArtMime = "image/jpeg",
        });
        return path;
    }

    /// <summary>A byte source with no file behind it, like a stream over HTTP ranges.</summary>
    private sealed class InMemory(string name, byte[] bytes) : TagLib.File.IFileAbstraction
    {
        public string Name => name;
        public Stream ReadStream => new MemoryStream(bytes, writable: false);
        public Stream WriteStream => throw new NotSupportedException();
        public void CloseStream(Stream stream) => stream.Dispose();
    }

    [Theory]
    [InlineData("x.mp3")]
    [InlineData("x.flac")]
    public void Read_from_an_abstraction_matches_read_from_the_path(string name)
    {
        var path = Tagged(name, name.EndsWith(".mp3") ? MinimalMp3() : MinimalFlac());
        var fromPath = TagReader.Read(path);

        var fromSource = TagReader.Read(new InMemory(name, File.ReadAllBytes(path)));

        Assert.Equal("Halo", fromSource.Title);
        Assert.Equal("Depeche Mode", fromSource.Artist);
        Assert.Equal("Depeche Mode", fromSource.AlbumArtist);
        Assert.Equal("Violator", fromSource.Album);
        Assert.Equal(3u, fromSource.TrackNumber);
        Assert.Equal(12u, fromSource.TrackCount);
        Assert.Equal(1u, fromSource.DiscNumber);
        Assert.Equal(2u, fromSource.DiscCount);
        Assert.Equal(1979u, fromSource.Year);
        Assert.Equal("Synth-pop", fromSource.Genre);
        Assert.Equal(fromPath.RpmId, fromSource.RpmId);
        Assert.Equal("5f0c1d2e-3a4b-4c5d-8e6f-708192a3b4c5", fromSource.RpmId);
        Assert.True(fromSource.HasArt);
        // The FLAC fixture has no audio frames, so TagLib gives it no length and the path read takes the
        // length from ffmpeg, which this overload does not use. Only the MP3 has frames to measure.
        if (name.EndsWith(".mp3"))
        {
            Assert.True(fromSource.DurationSeconds > 0);
            Assert.Equal(fromPath.DurationSeconds, fromSource.DurationSeconds, 0.05);
        }
        Assert.Equal(Path.GetExtension(name), fromSource.Extension);
    }

    [Theory]
    [InlineData("x.mp3")]
    [InlineData("x.flac")]
    public void LoadArt_from_an_abstraction_returns_the_embedded_cover(string name)
    {
        var path = Tagged(name, name.EndsWith(".mp3") ? MinimalMp3() : MinimalFlac());

        var art = TagReader.LoadArt(new InMemory(name, File.ReadAllBytes(path)));

        Assert.NotNull(art);
        Assert.Equal(TagReader.LoadArt(path)!.Value.Bytes, art.Value.Bytes);
        Assert.Equal("image/jpeg", art.Value.Mime);
    }

    /// <summary>A byte source that counts the bytes read from it.</summary>
    private sealed class Counted(string name, byte[] bytes) : TagLib.File.IFileAbstraction
    {
        public long BytesRead { get; private set; }
        public string Name => name;
        public Stream ReadStream => new CountingStream(bytes, n => BytesRead += n);
        public Stream WriteStream => throw new NotSupportedException();
        public void CloseStream(Stream stream) => stream.Dispose();

        private sealed class CountingStream(byte[] bytes, Action<int> counted) : MemoryStream(bytes, writable: false)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = base.Read(buffer, offset, count);
                counted(n);
                return n;
            }

            public override int Read(Span<byte> buffer)
            {
                var n = base.Read(buffer);
                counted(n);
                return n;
            }
        }
    }

    [Fact]
    public void Read_from_an_abstraction_skips_the_bytes_of_a_large_picture_and_LoadArt_still_reads_it()
    {
        var picture = new byte[2 * 1024 * 1024];
        Jpeg.CopyTo(picture, 0);
        var path = Path.Combine(_root, "big.mp3");
        File.WriteAllBytes(path, MinimalMp3());
        TagReader.WriteAll(path, new TrackInfo
        {
            FilePath = path, Extension = ".mp3", Title = "Halo", Album = "Violator",
            PendingArt = picture, PendingArtMime = "image/jpeg",
        });
        var bytes = File.ReadAllBytes(path);

        var tags = new Counted("big.mp3", bytes);
        var info = TagReader.Read(tags);
        var art = TagReader.LoadArt(new Counted("big.mp3", bytes));

        Assert.Equal(("Halo", "Violator", true), (info.Title, info.Album, info.HasArt));
        Assert.True(tags.BytesRead < picture.Length / 4, $"Read took {tags.BytesRead} bytes of a {bytes.Length} byte file.");
        Assert.Equal(picture, art?.Bytes);
    }

    [Fact]
    public void A_stream_that_is_not_audio_reads_as_unreadable()
    {
        var noise = new byte[4096];
        new Random(7).NextBytes(noise);

        var info = TagReader.Read(new InMemory("x.flac", noise));

        Assert.Equal(FileAvailability.Unreadable, info.Availability);
        Assert.Null(TagReader.LoadArt(new InMemory("x.flac", noise)));
    }
}
