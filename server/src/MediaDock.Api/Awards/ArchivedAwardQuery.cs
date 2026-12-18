using MediaDock.Infrastructure.Persistence;

namespace MediaDock.Api.Awards;

internal sealed class ArchivedAwardQuery
{
    public long Id { get; init; }
    public long TitleId { get; init; }
    public required string ImdbId { get; init; }
    public required string Source { get; init; }
    public required string Key { get; init; }
    public required string Category { get; init; }
    public required string Title { get; init; }
    public string? Detail { get; init; }
    public int? FilmYear { get; init; }
    public int Edition { get; init; }
    public bool Winner { get; init; }

    public static IQueryable<ArchivedAwardQuery> Linked(MediaDockDbContext db, string? participatingMedia = null) =>
        from fact in db.AwardNominations
        join work in db.AwardNominationWorks on fact.Id equals work.NominationId
        join category in db.AwardCategories on fact.CategoryId equals category.Id
        join edition in db.AwardEditions on fact.EditionId equals edition.Id
        join movie in db.OscarMovies on work.OscarMovieId equals movie.Id into movies
        from movie in movies.DefaultIfEmpty()
        join globe in db.GoldenGlobeTitles on work.GoldenGlobeTitleId equals globe.Id into globes
        from globe in globes.DefaultIfEmpty()
        where fact.Outcome != null && (participatingMedia == null || db.AwardCategoryParticipation.Any(setting => setting.CategoryId == category.Id && setting.Enabled))
            && ((movie != null && movie.ImdbId != null && movie.ImdbTitle!.MediaType == "movie" && (participatingMedia == null || participatingMedia == "movie")) ||
                (globe != null && globe.ImdbId != null && globe.ImdbTitle!.MediaType == globe.NomineeType && (participatingMedia == null || participatingMedia == globe.NomineeType)))
        select new ArchivedAwardQuery
        {
            Id = fact.Id, Source = fact.Source, Key = category.StableKey, Title = work.Label, Detail = fact.Detail,
            TitleId = work.OscarMovieId ?? work.GoldenGlobeTitleId!.Value,
            ImdbId = movie != null ? movie.ImdbId! : globe.ImdbId!, Winner = fact.Outcome == "won", FilmYear = work.FilmYear,
            Edition = fact.Source == "oscar" ? edition.CeremonyNumber!.Value : edition.CeremonyYear!.Value,
            Category = (from card in db.AwardCardObservations join section in db.AwardSectionObservations on card.SectionId equals section.Id
                        where card.NominationId == fact.Id orderby card.Id descending select section.RawLabel).FirstOrDefault() ?? category.StableKey
        };
}