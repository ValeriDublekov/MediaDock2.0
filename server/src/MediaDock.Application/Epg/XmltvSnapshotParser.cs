using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace MediaDock.Application.Epg;

public sealed record EpgSlot(
    string ChannelId,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string OriginalTitle,
    string? Description,
    EpgParsedTitle Title);

public sealed record EpgRejectedSlot(string ChannelId, DateTimeOffset? StartsAt, string Reason);

public sealed record EpgSnapshot(
    IReadOnlyList<EpgSlot> Slots,
    IReadOnlyList<EpgRejectedSlot> Rejected,
    IReadOnlySet<string> MissingChannels);

public sealed class XmltvSnapshotParser(int maximumCompressedBytes = 50 * 1024 * 1024, int maximumXmlBytes = 256 * 1024 * 1024)
{
    private static readonly uint[] CrcTable = CreateCrcTable();

    public async Task<EpgSnapshot> ParseAsync(Stream input, IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(activeChannelIds);
        if (maximumCompressedBytes < 18 || maximumXmlBytes < 1)
        {
            throw new InvalidOperationException("Invalid XMLTV size limits.");
        }

        var compressed = await ReadLimitedAsync(input, maximumCompressedBytes, cancellationToken);
        if (compressed.Length < 18 || compressed[0] != 0x1f || compressed[1] != 0x8b)
        {
            throw new InvalidDataException("Invalid gzip snapshot.");
        }

        await using var compressedStream = new MemoryStream(compressed, writable: false);
        await using var gzip = new GZipStream(compressedStream, CompressionMode.Decompress);
        var xml = await ReadLimitedAsync(gzip, maximumXmlBytes, cancellationToken);
        var trailer = compressed.AsSpan(compressed.Length - 8);
        if (BinaryPrimitives.ReadUInt32LittleEndian(trailer) != CalculateCrc32(xml, cancellationToken) ||
            BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]) != (uint)xml.Length)
        {
            throw new InvalidDataException("Invalid gzip trailer.");
        }

        using var xmlStream = new MemoryStream(xml, writable: false);
        using var reader = XmlReader.Create(xmlStream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maximumXmlBytes,
        });
        XDocument document;
        try
        {
            document = XDocument.Load(reader);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("Invalid XMLTV document.", exception);
        }
        if (document.Root?.Name != "tv")
        {
            throw new InvalidDataException("Invalid XMLTV root.");
        }

        var observed = new HashSet<string>(StringComparer.Ordinal);
        var slots = new List<EpgSlot>();
        var rejected = new List<EpgRejectedSlot>();
        foreach (var element in document.Root.Elements("programme"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var channel = (string?)element.Attribute("channel");
            if (channel is null || !activeChannelIds.Contains(channel))
            {
                continue;
            }

            observed.Add(channel);
            var startValid = TryParseTime((string?)element.Attribute("start"), out var start);
            var endText = (string?)element.Attribute("stop");
            var endValid = endText is null || TryParseTime(endText, out _);
            DateTimeOffset? end = endText is null || !endValid ? null : ParseTime(endText);
            var title = ((string?)element.Element("title"))?.Trim();
            var reason = !startValid ? "invalid_start" :
                !endValid || (end.HasValue && end <= start) ? "invalid_stop" :
                string.IsNullOrWhiteSpace(title) ? "empty_title" : null;
            if (reason is not null)
            {
                rejected.Add(new EpgRejectedSlot(channel, startValid ? start : null, reason));
                continue;
            }

            var description = ((string?)element.Element("desc"))?.Trim();
            slots.Add(new EpgSlot(channel, start, end, title!, string.IsNullOrEmpty(description) ? null : description, EpgTitleParser.Parse(title!)));
        }

        var accepted = new List<EpgSlot>();
        foreach (var group in slots.GroupBy(slot => (slot.ChannelId, slot.StartsAt)))
        {
            var variants = group.Distinct().ToArray();
            if (variants.Length == 1)
            {
                accepted.Add(variants[0]);
            }
            else
            {
                rejected.Add(new EpgRejectedSlot(group.Key.ChannelId, group.Key.StartsAt, "conflicting_duplicate"));
            }
        }

        if (accepted.Count == 0)
        {
            throw new InvalidDataException("Snapshot contains no applicable valid slots.");
        }

        return new EpgSnapshot(accepted, rejected, activeChannelIds.Except(observed, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
    }

    private static bool TryParseTime(string? value, out DateTimeOffset result)
    {
        result = default;
        if (value is null || value.Length != 20 || value[14] != ' ' || (value[15] != '+' && value[15] != '-'))
        {
            return false;
        }

        var formatted = value.Insert(18, ":");
        if (!DateTimeOffset.TryParseExact(formatted, "yyyyMMddHHmmss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
        {
            return false;
        }

        result = result.ToUniversalTime();
        return true;
    }

    private static DateTimeOffset ParseTime(string value)
    {
        TryParseTime(value, out var result);
        return result;
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + read > limit)
            {
                throw new InvalidDataException("XMLTV snapshot exceeds its size limit.");
            }

            buffer.Write(chunk, 0, read);
        }
    }

    private static uint CalculateCrc32(byte[] bytes, CancellationToken cancellationToken)
    {
        var crc = uint.MaxValue;
        for (var index = 0; index < bytes.Length; index++)
        {
            if ((index & 0xffff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            crc = (crc >> 8) ^ CrcTable[(crc ^ bytes[index]) & 0xff];
        }

        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
            }

            table[index] = crc;
        }

        return table;
    }
}