using System.IO.Compression;
using System.Text;
using MediaDock.Application.Epg;

namespace MediaDock.UnitTests;

public sealed class XmltvSnapshotParserTests
{
    private static readonly IReadOnlySet<string> Channels = new HashSet<string>(["btv.bg", "missing.bg"], StringComparer.Ordinal);

    [Fact]
    public async Task ParsesOffsetsMissingEndAndReportsInvalidAndConflictingSlots()
    {
        const string xml = """
            <tv>
              <programme channel="btv.bg" start="20261212003000 +0200" stop="20261212013000 +0200"><title>Сериал - сезон 1 епизод 2</title><desc>Първо</desc></programme>
              <programme channel="btv.bg" start="20261212013000 +0200"><title>Малкълм</title></programme>
              <programme channel="btv.bg" start="20261212023000 +0200"><title>Едно</title></programme>
              <programme channel="btv.bg" start="20261212023000 +0200"><title>Друго</title></programme>
              <programme channel="btv.bg" start="bad"><title>Невалидно</title></programme>
              <programme channel="other.bg" start="20261212000000 +0200"><title>Игнорирано</title></programme>
            </tv>
            """;
        await using var input = Compress(xml);

        var result = await new XmltvSnapshotParser().ParseAsync(input, Channels);

        Assert.Equal(2, result.Slots.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 22, 30, 0, TimeSpan.Zero), result.Slots[0].StartsAt);
        Assert.Equal(2, result.Slots[0].Title.EpisodeNumber);
        Assert.Null(result.Slots[1].EndsAt);
        Assert.Contains(result.Rejected, item => item.Reason == "invalid_start" && item.StartsAt is null);
        Assert.Contains(result.Rejected, item => item.Reason == "conflicting_duplicate");
        Assert.Contains("missing.bg", result.MissingChannels);
    }

    [Fact]
    public async Task CollapsesIdenticalDuplicates()
    {
        const string xml = "<tv><programme channel='btv.bg' start='20261212003000 +0200'><title>Филм</title></programme><programme channel='btv.bg' start='20261212003000 +0200'><title>Филм</title></programme></tv>";
        await using var input = Compress(xml);

        var result = await new XmltvSnapshotParser().ParseAsync(input, Channels);

        Assert.Single(result.Slots);
        Assert.Empty(result.Rejected);
    }

    [Theory]
    [InlineData("<!DOCTYPE tv [<!ENTITY x 'test'>]><tv><programme channel='btv.bg' start='20261212003000 +0200'><title>&x;</title></programme></tv>")]
    [InlineData("<tv><programme></tv>")]
    [InlineData("<other />")]
    [InlineData("<tv />")]
    public async Task RejectsUnsafeOrInapplicableSnapshots(string xml)
    {
        await using var input = Compress(xml);
        await Assert.ThrowsAsync<InvalidDataException>(() => new XmltvSnapshotParser().ParseAsync(input, Channels));
    }

    [Fact]
    public async Task RejectsTruncatedGzipAndOversizedXml()
    {
        await using var input = Compress("<tv><programme channel='btv.bg' start='20261212003000 +0200'><title>Филм</title></programme></tv>");
        var truncated = input.ToArray()[..^2];
        await Assert.ThrowsAsync<InvalidDataException>(() => new XmltvSnapshotParser().ParseAsync(new MemoryStream(truncated), Channels));
        input.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => new XmltvSnapshotParser(maximumXmlBytes: 16).ParseAsync(input, Channels));
    }

    [Fact]
    public async Task RejectsBadTrailerAndOversizedCompressedInput()
    {
        await using var input = Compress("<tv><programme channel='btv.bg' start='20261212003000 +0200'><title>Филм</title></programme></tv>");
        var corrupt = input.ToArray();
        corrupt[^8] ^= 0x01;
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => new XmltvSnapshotParser().ParseAsync(new MemoryStream(corrupt), Channels));
        input.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => new XmltvSnapshotParser(maximumCompressedBytes: 18).ParseAsync(input, Channels));
    }

    [Fact]
    public async Task RejectsInvalidEndWithoutDiscardingValidSlot()
    {
        const string xml = "<tv><programme channel='btv.bg' start='20261212003000 +0200' stop='20261212000000 +0200'><title>Invalid</title></programme><programme channel='btv.bg' start='20261212013000 +0200'><title>Valid</title></programme></tv>";
        await using var input = Compress(xml);

        var result = await new XmltvSnapshotParser().ParseAsync(input, Channels);

        Assert.Single(result.Slots);
        Assert.Equal("invalid_stop", Assert.Single(result.Rejected).Reason);
    }

    private static MemoryStream Compress(string xml)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(xml));
        }

        output.Position = 0;
        return output;
    }
}