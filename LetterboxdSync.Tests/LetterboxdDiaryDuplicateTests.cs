using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LetterboxdSync;
using Xunit;

namespace Jellyfin.Plugin.LetterboxdSync.Tests;

public class LetterboxdDiaryDuplicateTests
{
    [Fact]
    public async Task GetFilmDiaryEntries_QueriesTheFilmAndKeepsOnlyItsEntries()
    {
        var handler = new StubHandler(request => JsonResponse(request.RequestUri!.AbsolutePath switch
        {
            "/api/v0/auth/token" => "{\"access_token\":\"access\",\"refresh_token\":\"refresh\"}",
            "/api/v0/log-entries" => "{\"items\":["
                + "{\"film\":{\"id\":\"film-lid\"},\"diaryDetails\":{\"diaryDate\":\"2026-11-14\"}},"
                + "{\"film\":{\"id\":\"other-lid\"},\"diaryDetails\":{\"diaryDate\":\"2026-11-14\"}}]}",
            _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}")
        }));
        var api = new LetterboxdApi(null, handler);
        await api.AuthenticateWithRefreshToken("refresh");

        var entries = await api.GetFilmDiaryEntries("member-lid", "film-lid");

        var entry = Assert.Single(entries);
        Assert.Equal("film-lid", entry.FilmId);
        Assert.Equal(new DateTime(2026, 11, 14), entry.DiaryDate?.Date);
        var diaryRequest = Assert.Single(handler.Requests.Where(r => r.RequestUri!.AbsolutePath == "/api/v0/log-entries"));
        Assert.Contains("member=member-lid", diaryRequest.RequestUri!.Query);
        Assert.Contains("film=film-lid", diaryRequest.RequestUri.Query);
        Assert.Contains("where=HasDiaryDate", diaryRequest.RequestUri.Query);
    }

    [Fact]
    public void HasEntryOn_MatchesTheSameCalendarDay()
    {
        var entries = new[] { Entry(new DateTime(2026, 11, 14)) };

        Assert.True(LetterboxdMovieSync.HasEntryOn(entries, new DateTime(2026, 11, 14, 23, 59, 0)));
    }

    [Fact]
    public void HasEntryOn_DoesNotTreatAnotherDayAsDuplicate()
    {
        // Rewatching on a later day must still create a new diary entry.
        var entries = new[] { Entry(new DateTime(2026, 11, 14)) };

        Assert.False(LetterboxdMovieSync.HasEntryOn(entries, new DateTime(2026, 11, 15)));
    }

    [Theory]
    [InlineData(1, 0, false)] // first viewing anywhere
    [InlineData(2, 0, true)]  // seen twice in Jellyfin
    [InlineData(1, 1, true)]  // first in Jellyfin, already in the Letterboxd diary
    public void IsRewatch_CountsJellyfinPlaysAndExistingDiaryEntries(int playCount, int existingEntries, bool expected)
    {
        var entries = Enumerable.Range(0, existingEntries).Select(_ => Entry(new DateTime(2025, 1, 1))).ToList();

        Assert.Equal(expected, LetterboxdMovieSync.IsRewatch(playCount, entries));
    }

    private static DiaryEntry Entry(DateTime date) => new() { FilmId = "film-lid", DiaryDate = date };

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public System.Collections.Generic.List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_respond(request));
        }
    }
}
