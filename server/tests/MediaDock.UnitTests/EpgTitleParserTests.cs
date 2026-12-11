using MediaDock.Application.Epg;

namespace MediaDock.UnitTests;

public sealed class EpgTitleParserTests
{
    [Theory]
    [InlineData("История на автомобилите - сезон 1 епизод 2", "История на автомобилите", 1, 2)]
    [InlineData("Заглавие 42 – сезон 3 епизод 10", "Заглавие 42", 3, 10)]
    public void ParsesOnlyExplicitEpisode(string input, string name, int season, int episode)
    {
        var result = EpgTitleParser.Parse(input);

        Assert.Equal(name, result.Name);
        Assert.True(result.IsSeries);
        Assert.Equal(season, result.SeasonNumber);
        Assert.Equal(episode, result.EpisodeNumber);
    }

    [Theory]
    [InlineData("Магнум – сериал, сезон 2", "Магнум", true)]
    [InlineData("Малкълм", "Малкълм", false)]
    [InlineData("Предаване - 2 епизода", "Предаване - 2 епизода", false)]
    public void DoesNotInventEpisodeNumbers(string input, string name, bool isSeries)
    {
        var result = EpgTitleParser.Parse(input);

        Assert.Equal(name, result.Name);
        Assert.Equal(isSeries, result.IsSeries);
        Assert.Null(result.SeasonNumber);
        Assert.Null(result.EpisodeNumber);
    }

    [Fact]
    public void NormalizesWhitespaceCaseAndDashVariants()
    {
        Assert.Equal("заглавие - 42", EpgTitleParser.Normalize("  ЗАГЛАВИЕ  –  42  "));
    }
}