using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MediaDock.Application.AwardImports;

public abstract record AwardLegacyRow(long Id, string ImportKey, long? TitleId, bool Winner)
{
    public abstract string Source { get; }
    public abstract string Table { get; }
    public abstract IEnumerable<string> Aliases();
    internal abstract bool Supports(AwardContest contest);

    protected static string Key(params string[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("v1:" + string.Join('\u001f', parts))));
}

public sealed record OscarLegacyRow(long Id, string ImportKey, long? TitleId, bool Winner, int Ceremony,
    string Class, string Category, string CanonicalCategory, string Name, string Nominees, string NomineeIds,
    string Detail, string StableKey, string FilmTitle, int FilmYear, string? ImdbId)
    : AwardLegacyRow(Id, ImportKey, TitleId, Winner)
{
    public override string Source => "oscar";
    public override string Table => "oscar_nominations";
    internal override bool Supports(AwardContest contest) => contest.Edition.CeremonyNumber == Ceremony
        && contest.Category.Key == CanonicalCategory;

    public override IEnumerable<string> Aliases()
    {
        static string Normalize(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string Nomination(string film) => Key(Ceremony.ToString(CultureInfo.InvariantCulture),
            CanonicalCategory.Trim().ToUpperInvariant(), film, Normalize(string.IsNullOrWhiteSpace(NomineeIds) ? Name : NomineeIds),
            Normalize(Nominees), Normalize(Detail));

        yield return ImportKey;
        if (!string.IsNullOrWhiteSpace(StableKey)) yield return Nomination(StableKey);
        if (!string.IsNullOrWhiteSpace(FilmTitle))
            yield return Nomination($"title:{Normalize(FilmTitle).ToLowerInvariant()}|{FilmYear.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(ImdbId)) yield return Nomination($"imdb:{ImdbId.ToLowerInvariant()}");
    }
}

public sealed record GlobeLegacyRow(long Id, string ImportKey, long? TitleId, bool Winner, long AwardId,
    string Award, string CategoryKey, string Title, int Year, string NomineeType)
    : AwardLegacyRow(Id, ImportKey, TitleId, Winner)
{
    public override string Source => "golden_globes";
    public override string Table => "golden_globe_nominations";
    internal override bool Supports(AwardContest contest) => contest.Edition.CeremonyYear == Year
        && contest.Category.Key == CategoryKey;

    public override IEnumerable<string> Aliases()
    {
        yield return ImportKey;
        if (TitleId == null || string.IsNullOrWhiteSpace(Title)) yield break;
        yield return ImportKeyFor(Year, true, Award, Title);
        yield return ImportKeyFor(Year, false, Award, Title);
    }

    public static string ImportKeyFor(int year, bool winner, string award, string title) =>
        Key(year.ToString(CultureInfo.InvariantCulture), winner ? "True" : "False", award, title);
}