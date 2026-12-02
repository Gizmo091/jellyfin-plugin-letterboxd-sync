using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.LetterboxdSync.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LetterboxdSync;

/// <summary>
/// Shared logic for logging a single played Jellyfin movie to Letterboxd. Used by both the daily
/// scheduled task and the real-time (playback-finished) sync so they behave identically.
/// </summary>
internal static class LetterboxdMovieSync
{
    /// <summary>
    /// Converts a Jellyfin personal rating (0-10 scale) to a Letterboxd star rating (0.5-5.0 in 0.5
    /// steps). Returns 0 when there is no usable rating (Letterboxd's minimum is half a star).
    /// </summary>
    public static double ToLetterboxdRating(double? jellyfinRating)
    {
        if (jellyfinRating is not { } r || r <= 0)
        {
            return 0;
        }

        // Jellyfin 0-10 maps onto Letterboxd half-stars (0-10), so one star = round(rating) / 2.
        var stars = Math.Round(r, MidpointRounding.AwayFromZero) / 2.0;
        return Math.Clamp(stars, 0.5, 5.0);
    }

    /// <summary>
    /// Logs <paramref name="movie"/> to Letterboxd for <paramref name="account"/> using the supplied
    /// (already authenticated) <paramref name="api"/> and member id. A viewing that already has a
    /// diary entry for the same film and date is skipped. Returns true when Letterboxd was contacted
    /// (so the caller can pace its requests), false when the film was skipped without any API call.
    /// </summary>
    public static async Task<bool> LogMovieAsync(
        LetterboxdApi api,
        BaseItem movie,
        User user,
        UserItemData userData,
        string memberId,
        Account account,
        ILogger logger)
    {
        var title = movie.OriginalTitle ?? movie.Name;

        if (!int.TryParse(movie.GetProviderId(MetadataProvider.Tmdb), out var tmdbId))
        {
            logger.LogWarning(
                "Film does not have TmdbId. User: {Username} ({UserId}) Movie: {Movie}",
                user.Username,
                user.Id.ToString("N"),
                title);
            return false;
        }

        var filmResult = await api.SearchFilmByTmdbId(tmdbId).ConfigureAwait(false);
        if (filmResult == null)
        {
            logger.LogWarning(
                "Film not found on Letterboxd. User: {Username} ({UserId}) Movie: {Movie} ({TmdbId})",
                user.Username,
                user.Id.ToString("N"),
                title,
                tmdbId);
            return true;
        }

        var favorite = account.SendFavorite && movie.IsFavoriteOrLiked(user, userData);
        var rating = account.SendRating ? ToLetterboxdRating(userData.Rating) : 0;

        // Letterboxd's diary needs a date; fall back to today if Jellyfin has none.
        var viewingDate = (userData.LastPlayedDate ?? DateTime.Now).Date;

        var existingEntries = await api.GetFilmDiaryEntries(memberId, filmResult.FilmId).ConfigureAwait(false);
        if (HasEntryOn(existingEntries, viewingDate))
        {
            logger.LogInformation(
                "Film already has a Letterboxd diary entry for {ViewingDate}; skipping. User: {Username} ({UserId}) Movie: {Movie} ({TmdbId})",
                viewingDate,
                user.Username,
                user.Id.ToString("N"),
                title,
                tmdbId);
            return true;
        }

        var rewatch = IsRewatch(userData.PlayCount, existingEntries);
        await api.MarkAsWatched(filmResult.FilmId, viewingDate, tags: null, liked: favorite, rating: rating, rewatch: rewatch).ConfigureAwait(false);

        logger.LogInformation(
            "Film logged in Letterboxd. User: {Username} ({UserId}) Movie: {Movie} ({TmdbId}) Date: {ViewingDate} Rating: {Rating} Rewatch: {Rewatch}",
            user.Username,
            user.Id.ToString("N"),
            title,
            tmdbId,
            viewingDate,
            rating,
            rewatch);

        return true;
    }

    /// <summary>
    /// Whether one of <paramref name="entries"/> is already logged on the calendar day of
    /// <paramref name="viewingDate"/>.
    /// </summary>
    internal static bool HasEntryOn(IEnumerable<DiaryEntry> entries, DateTime viewingDate)
        => entries.Any(entry => entry.DiaryDate?.Date == viewingDate.Date);

    /// <summary>
    /// A viewing is a rewatch when Jellyfin has played the film more than once, or when the film is
    /// already in the Letterboxd diary (seen before outside Jellyfin, e.g. at the cinema).
    /// </summary>
    internal static bool IsRewatch(int playCount, IReadOnlyCollection<DiaryEntry> existingEntries)
        => playCount > 1 || existingEntries.Count > 0;
}
