using System.Buffers.Binary;

namespace FunSend.Services.Videos;

/// <summary>
/// Reads how long a video is from the file itself.
///
/// The browser reports a length before uploading, but it is the client
/// talking, so it decides nothing on its own: a request can carry any number
/// at all. This reads the container's own header instead.
///
/// MP4 and MOV share the ISO base media layout, so one walk covers both: the
/// top-level boxes are followed by size to find `moov`, then its children to
/// find `mvhd`, which carries a timescale and a duration. WebM is Matroska, so
/// the EBML elements are walked to Segment, then to Info, for its TimecodeScale
/// and Duration.
///
/// Nothing here decodes video. It reads a few hundred bytes of header and
/// seeks; a file whose header it does not understand simply returns null, and
/// the caller decides what to do about that.
/// </summary>
public interface IVideoDurationReader
{
    /// <summary>
    /// The length in seconds, rounded up, or null when the file cannot be
    /// read or is not a container this understands. The stream is left where
    /// it started.
    /// </summary>
    Task<int?> TryReadSecondsAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IVideoDurationReader"/>
public class VideoDurationReader : IVideoDurationReader
{
    /// <summary>A cap on how many boxes or elements are walked before giving up.</summary>
    private const int MaxElements = 256;

    public async Task<int?> TryReadSecondsAsync(
        Stream content,
        string extension,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Walking the header means seeking around it. A stream that cannot
        // seek would have to be copied whole, and a video is too big for that.
        if (!content.CanSeek)
        {
            return null;
        }

        var start = content.Position;

        try
        {
            content.Position = 0;

            var seconds = extension.ToLowerInvariant() switch
            {
                ".mp4" or ".mov" or ".m4v" => await ReadIsoBaseMediaAsync(content, cancellationToken),
                ".webm" or ".mkv" => await ReadMatroskaAsync(content, cancellationToken),
                _ => null
            };

            return seconds is > 0 ? (int)Math.Ceiling(seconds.Value) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException)
        {
            // A truncated or malformed header is not an error here: the caller
            // falls back and the validator still bounds what it accepts.
            return null;
        }
        finally
        {
            content.Position = start;
        }
    }

    // --- MP4 / MOV --------------------------------------------------------

    private static async Task<double?> ReadIsoBaseMediaAsync(
        Stream content,
        CancellationToken cancellationToken)
    {
        var moov = await FindBoxAsync(content, content.Length, "moov", cancellationToken);

        if (moov is null)
        {
            return null;
        }

        content.Position = moov.Value.ContentStart;
        var mvhd = await FindBoxAsync(content, moov.Value.ContentEnd, "mvhd", cancellationToken);

        if (mvhd is null)
        {
            return null;
        }

        content.Position = mvhd.Value.ContentStart;

        // version (1) + flags (3), then the times. Version 1 widens the
        // creation, modification and duration fields to 64 bits.
        var head = await ReadExactlyAsync(content, 4, cancellationToken);
        var version = head[0];

        var body = version == 1
            ? await ReadExactlyAsync(content, 28, cancellationToken)
            : await ReadExactlyAsync(content, 16, cancellationToken);

        uint timescale;
        double duration;

        if (version == 1)
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4));
            duration = BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(20, 8));
        }
        else
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(8, 4));
            duration = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(12, 4));
        }

        return timescale == 0 ? null : duration / timescale;
    }

    private readonly record struct Box(long ContentStart, long ContentEnd);

    /// <summary>
    /// Walks boxes from the current position up to <paramref name="limit"/>,
    /// following each box's own size, and returns the first one with this type.
    /// </summary>
    private static async Task<Box?> FindBoxAsync(
        Stream content,
        long limit,
        string type,
        CancellationToken cancellationToken)
    {
        for (var walked = 0; walked < MaxElements && content.Position + 8 <= limit; walked++)
        {
            var boxStart = content.Position;
            var header = await ReadExactlyAsync(content, 8, cancellationToken);

            long size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
            var name = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            var headerLength = 8L;

            switch (size)
            {
                case 1:
                    // A 64-bit size follows the type.
                    var large = await ReadExactlyAsync(content, 8, cancellationToken);
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(large);
                    headerLength = 16L;
                    break;

                case 0:
                    // Runs to the end of the file.
                    size = limit - boxStart;
                    break;
            }

            if (size < headerLength || boxStart + size > limit)
            {
                return null;
            }

            if (name == type)
            {
                return new Box(boxStart + headerLength, boxStart + size);
            }

            content.Position = boxStart + size;
        }

        return null;
    }

    // --- WebM / Matroska --------------------------------------------------

    private static async Task<double?> ReadMatroskaAsync(
        Stream content,
        CancellationToken cancellationToken)
    {
        const ulong SegmentId = 0x18538067;
        const ulong InfoId = 0x1549A966;
        const ulong TimecodeScaleId = 0x2AD7B1;
        const ulong DurationId = 0x4489;

        var segment = await FindElementAsync(content, content.Length, SegmentId, cancellationToken);

        if (segment is null)
        {
            return null;
        }

        content.Position = segment.Value.ContentStart;
        var info = await FindElementAsync(content, segment.Value.ContentEnd, InfoId, cancellationToken);

        if (info is null)
        {
            return null;
        }

        // The default when the file does not say: one millisecond, in nanoseconds.
        double timecodeScale = 1_000_000;
        double? duration = null;

        content.Position = info.Value.ContentStart;

        for (var walked = 0;
            walked < MaxElements && content.Position < info.Value.ContentEnd;
            walked++)
        {
            var element = await ReadElementHeaderAsync(content, info.Value.ContentEnd, cancellationToken);

            if (element is null)
            {
                break;
            }

            var (id, contentStart, contentEnd) = element.Value;
            var length = (int)Math.Min(contentEnd - contentStart, 8);

            if (id == TimecodeScaleId && length > 0)
            {
                content.Position = contentStart;
                timecodeScale = ReadUnsigned(await ReadExactlyAsync(content, length, cancellationToken));
            }
            else if (id == DurationId && length is 4 or 8)
            {
                content.Position = contentStart;
                var bytes = await ReadExactlyAsync(content, length, cancellationToken);

                duration = length == 4
                    ? BinaryPrimitives.ReadSingleBigEndian(bytes)
                    : BinaryPrimitives.ReadDoubleBigEndian(bytes);
            }

            content.Position = contentEnd;
        }

        return duration is null || timecodeScale <= 0
            ? null
            : duration.Value * timecodeScale / 1_000_000_000d;
    }

    private readonly record struct Element(ulong Id, long ContentStart, long ContentEnd);

    private static async Task<Element?> FindElementAsync(
        Stream content,
        long limit,
        ulong id,
        CancellationToken cancellationToken)
    {
        for (var walked = 0; walked < MaxElements && content.Position < limit; walked++)
        {
            var element = await ReadElementHeaderAsync(content, limit, cancellationToken);

            if (element is null)
            {
                return null;
            }

            if (element.Value.Id == id)
            {
                return element;
            }

            content.Position = element.Value.ContentEnd;
        }

        return null;
    }

    /// <summary>
    /// Reads one EBML element header: a class-ID whose leading zeroes give its
    /// width and keep their marker bit, then a size whose marker bit is dropped.
    /// </summary>
    private static async Task<Element?> ReadElementHeaderAsync(
        Stream content,
        long limit,
        CancellationToken cancellationToken)
    {
        if (content.Position >= limit)
        {
            return null;
        }

        var first = await ReadExactlyAsync(content, 1, cancellationToken);
        var idWidth = LeadingOneWidth(first[0]);

        if (idWidth == 0 || content.Position + idWidth - 1 > limit)
        {
            return null;
        }

        ulong id = first[0];

        if (idWidth > 1)
        {
            var rest = await ReadExactlyAsync(content, idWidth - 1, cancellationToken);

            foreach (var b in rest)
            {
                id = (id << 8) | b;
            }
        }

        if (content.Position >= limit)
        {
            return null;
        }

        var sizeFirst = await ReadExactlyAsync(content, 1, cancellationToken);
        var sizeWidth = LeadingOneWidth(sizeFirst[0]);

        if (sizeWidth == 0)
        {
            return null;
        }

        // The marker bit is part of the width, not of the value.
        ulong size = (ulong)(sizeFirst[0] & (0xFF >> sizeWidth));

        if (sizeWidth > 1)
        {
            var rest = await ReadExactlyAsync(content, sizeWidth - 1, cancellationToken);

            foreach (var b in rest)
            {
                size = (size << 8) | b;
            }
        }

        var contentStart = content.Position;
        var contentEnd = contentStart + (long)size;

        // An unknown-size element (all value bits set) runs to the limit.
        if (contentEnd > limit || contentEnd < contentStart)
        {
            contentEnd = limit;
        }

        return new Element(id, contentStart, contentEnd);
    }

    /// <summary>How many bytes the value spans, from the position of the first 1 bit.</summary>
    private static int LeadingOneWidth(byte value)
    {
        for (var width = 1; width <= 8; width++)
        {
            if ((value & (0x80 >> (width - 1))) != 0)
            {
                return width;
            }
        }

        return 0;
    }

    private static double ReadUnsigned(byte[] bytes)
    {
        ulong value = 0;

        foreach (var b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }

    private static async Task<byte[]> ReadExactlyAsync(
        Stream content,
        int count,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        await content.ReadExactlyAsync(buffer, cancellationToken);

        return buffer;
    }
}
