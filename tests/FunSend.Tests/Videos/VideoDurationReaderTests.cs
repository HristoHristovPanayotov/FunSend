using System.Buffers.Binary;
using System.Text;
using FunSend.Services.Videos;

namespace FunSend.Tests.Videos;

/// <summary>
/// The container headers are built here byte by byte rather than checked in as
/// sample files: the parser's whole job is to read those bytes, so a test that
/// writes them says exactly what it expects to find.
/// </summary>
[TestFixture]
public class VideoDurationReaderTests
{
    private readonly VideoDurationReader _reader = new();

    // --- Builders ---------------------------------------------------------

    private static byte[] Box(string type, params byte[][] payload)
    {
        var body = payload.SelectMany(p => p).ToArray();
        var size = 8 + body.Length;
        var box = new byte[size];

        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)size);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);

        return box;
    }

    private static byte[] UInt32Be(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);

        return bytes;
    }

    private static byte[] UInt64Be(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);

        return bytes;
    }

    /// <summary>mvhd version 0: timescale and duration as 32-bit values.</summary>
    private static byte[] Mvhd0(uint timescale, uint duration) => Box(
        "mvhd",
        [0, 0, 0, 0],            // version 0 + flags
        UInt32Be(0),             // creation time
        UInt32Be(0),             // modification time
        UInt32Be(timescale),
        UInt32Be(duration));

    /// <summary>mvhd version 1: 64-bit times and duration.</summary>
    private static byte[] Mvhd1(uint timescale, ulong duration) => Box(
        "mvhd",
        [1, 0, 0, 0],            // version 1 + flags
        UInt64Be(0),             // creation time
        UInt64Be(0),             // modification time
        UInt32Be(timescale),
        UInt64Be(duration));

    private static byte[] Mp4(byte[] mvhd, bool moovLast = false)
    {
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom"), UInt32Be(512));
        var mdat = Box("mdat", new byte[64]);
        var moov = Box("moov", mvhd);

        return moovLast
            ? [.. ftyp, .. mdat, .. moov]
            : [.. ftyp, .. moov, .. mdat];
    }

    /// <summary>An EBML element: a one-byte id, a one-byte size marker, then the body.</summary>
    private static byte[] Element(uint id, params byte[][] payload)
    {
        var body = payload.SelectMany(p => p).ToArray();
        var idBytes = id switch
        {
            <= 0xFF => new[] { (byte)id },
            <= 0xFFFF => [(byte)(id >> 8), (byte)id],
            <= 0xFFFFFF => [(byte)(id >> 16), (byte)(id >> 8), (byte)id],
            _ => new[] { (byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id }
        };

        // Size as a four-byte value: marker bit 0x10 then three bytes.
        var size = new byte[4];
        size[0] = (byte)(0x10 | ((body.Length >> 24) & 0x0F));
        size[1] = (byte)(body.Length >> 16);
        size[2] = (byte)(body.Length >> 8);
        size[3] = (byte)body.Length;

        return [.. idBytes, .. size, .. body];
    }

    private static byte[] DoubleBe(double value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);

        return bytes;
    }

    private static byte[] Webm(double duration, ulong? timecodeScale = null)
    {
        var info = new List<byte[]>();

        if (timecodeScale is ulong scale)
        {
            info.Add(Element(0x2AD7B1, UInt32Be((uint)scale)));
        }

        info.Add(Element(0x4489, DoubleBe(duration)));

        var segment = Element(0x18538067, Element(0x1549A966, [.. info.SelectMany(i => i)]));
        var header = Element(0x1A45DFA3, [0x42, 0x86, 0x11, 0x01]);

        return [.. header, .. segment];
    }

    private Task<int?> ReadAsync(byte[] bytes, string extension)
        => _reader.TryReadSecondsAsync(new MemoryStream(bytes), extension);

    // --- MP4 and MOV ------------------------------------------------------

    [Test]
    public async Task Reads_the_length_from_an_mp4()
    {
        // 30 seconds at a timescale of 600.
        var seconds = await ReadAsync(Mp4(Mvhd0(600, 18_000)), ".mp4");

        Assert.That(seconds, Is.EqualTo(30));
    }

    [Test]
    public async Task Reads_the_length_from_a_mov_with_the_same_layout()
    {
        var seconds = await ReadAsync(Mp4(Mvhd0(1000, 45_000)), ".mov");

        Assert.That(seconds, Is.EqualTo(45));
    }

    [Test]
    public async Task Reads_a_64_bit_header()
    {
        var seconds = await ReadAsync(Mp4(Mvhd1(90_000, 5_400_000)), ".mp4");

        Assert.That(seconds, Is.EqualTo(60));
    }

    [Test]
    public async Task Finds_moov_even_when_it_is_at_the_end_of_the_file()
    {
        // Files that were not written for streaming put moov last.
        var seconds = await ReadAsync(Mp4(Mvhd0(600, 12_000), moovLast: true), ".mp4");

        Assert.That(seconds, Is.EqualTo(20));
    }

    [Test]
    public async Task Rounds_a_fraction_of_a_second_up()
    {
        // 30.5 seconds: a video just over the limit must not read as under it.
        var seconds = await ReadAsync(Mp4(Mvhd0(1000, 30_500)), ".mp4");

        Assert.That(seconds, Is.EqualTo(31));
    }

    [Test]
    public async Task A_timescale_of_zero_is_refused_rather_than_dividing_by_it()
    {
        var seconds = await ReadAsync(Mp4(Mvhd0(0, 1000)), ".mp4");

        Assert.That(seconds, Is.Null);
    }

    [Test]
    public async Task A_file_with_no_moov_returns_null()
    {
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom"), UInt32Be(512));

        Assert.That(await ReadAsync(ftyp, ".mp4"), Is.Null);
    }

    [Test]
    public async Task A_moov_with_no_mvhd_returns_null()
    {
        var moov = Box("moov", Box("trak", new byte[16]));

        Assert.That(await ReadAsync(moov, ".mp4"), Is.Null);
    }

    // --- WebM -------------------------------------------------------------

    [Test]
    public async Task Reads_the_length_from_a_webm()
    {
        // 42 000 milliseconds at the default scale of one millisecond.
        var seconds = await ReadAsync(Webm(42_000), ".webm");

        Assert.That(seconds, Is.EqualTo(42));
    }

    [Test]
    public async Task Honours_a_timecode_scale_the_file_states()
    {
        // 20 units of one second each.
        var seconds = await ReadAsync(Webm(20, timecodeScale: 1_000_000_000), ".webm");

        Assert.That(seconds, Is.EqualTo(20));
    }

    [Test]
    public async Task A_webm_with_no_duration_returns_null()
    {
        var segment = Element(0x18538067, Element(0x1549A966, Element(0x2AD7B1, UInt32Be(1_000_000))));

        Assert.That(await ReadAsync(segment, ".webm"), Is.Null);
    }

    // --- Refusals ---------------------------------------------------------

    [TestCase(".avi")]
    [TestCase(".txt")]
    [TestCase("")]
    public async Task A_container_it_does_not_understand_returns_null(string extension)
        => Assert.That(await ReadAsync(Mp4(Mvhd0(600, 18_000)), extension), Is.Null);

    [Test]
    public async Task Rubbish_returns_null_rather_than_throwing()
    {
        var rubbish = Encoding.UTF8.GetBytes("this is not a video at all, not even close");

        var asMp4 = await ReadAsync(rubbish, ".mp4");
        var asWebm = await ReadAsync(rubbish, ".webm");

        Assert.Multiple(() =>
        {
            Assert.That(asMp4, Is.Null);
            Assert.That(asWebm, Is.Null);
        });
    }

    [Test]
    public async Task A_truncated_header_returns_null_rather_than_throwing()
    {
        var full = Mp4(Mvhd0(600, 18_000));
        var truncated = full[..(full.Length / 3)];

        Assert.That(await ReadAsync(truncated, ".mp4"), Is.Null);
    }

    [Test]
    public async Task An_empty_file_returns_null()
    {
        Assert.That(await ReadAsync([], ".mp4"), Is.Null);
    }

    [Test]
    public async Task The_stream_is_left_where_it_started()
    {
        var stream = new MemoryStream(Mp4(Mvhd0(600, 18_000)))
        {
            Position = 4
        };

        await _reader.TryReadSecondsAsync(stream, ".mp4");

        Assert.That(stream.Position, Is.EqualTo(4), "the caller still has to save the file");
    }

    [Test]
    public async Task A_stream_that_cannot_seek_returns_null()
    {
        await using var unseekable = new UnseekableStream(Mp4(Mvhd0(600, 18_000)));

        Assert.That(await _reader.TryReadSecondsAsync(unseekable, ".mp4"), Is.Null);
    }

    private sealed class UnseekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
