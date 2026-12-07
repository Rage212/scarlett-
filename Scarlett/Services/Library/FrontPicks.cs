using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Library
{
    internal static class FrontPicks
    {
        internal sealed record Pick<T>(T Game, string Shelf);
        internal sealed record Store<T>(Pick<T>? Feature, Pick<T>? TopSpot, Pick<T>? BottomSpot, List<T> Deals) where T : class
        {
            internal IEnumerable<T> Games
            {
                get
                {
                    if (Feature != null) yield return Feature.Game;
                    if (TopSpot != null) yield return TopSpot.Game;
                    if (BottomSpot != null) yield return BottomSpot.Game;
                    foreach (var deal in Deals) yield return deal;
                }
            }
        }

        internal sealed record GamePass<T>(Pick<T>? Feature, List<T> Leaving, List<T> Coming) where T : class;

        internal static Store<T> ForStore<T>(IReadOnlyList<(string Title, List<T> Games)> shelves, Func<T, string> key) where T : class
        {
            IEnumerable<T> List(string title) => shelves.FirstOrDefault(s => s.Title == title).Games ?? Enumerable.Empty<T>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Pick<T>? Take(string title) => List(title).FirstOrDefault(game => used.Add(key(game))) is T game ? new(game, title) : null;

            var feature = Take("Top sellers") ?? Take("New releases");
            if (feature == null)
                foreach (var (title, _) in shelves)
                    if ((feature = Take(title)) != null) break;

            var top = Take("Free games") ?? Take("Top sellers");
            var bottom = Take("New releases") ?? Take("Top sellers");
            var deals = List("Deals").Where(game => used.Add(key(game))).Take(4).ToList();
            return new(feature, top, bottom, deals);
        }

        internal static GamePass<T> ForGamePass<T>(Func<string, IEnumerable<T>> list, IEnumerable<T> recommended,
            Func<T, string> key, Func<T, bool> installed, Func<T, DateOnly?> releaseDate, DateOnly today) where T : class
        {
            Pick<T>? Take(string title) => list(title).FirstOrDefault(game => !installed(game)) is T game ? new(game, title) : null;
            var feature = Take("Recently added") ?? Take("Most popular")
                ?? (recommended.FirstOrDefault() is T game ? new Pick<T>(game, "RecommendedForYou") : null);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (feature != null) used.Add(key(feature.Game));
            var leaving = list("Leaving soon").Where(game => used.Add(key(game))).Take(4).ToList();
            var coming = OrderComingSoon(list("Coming soon"), releaseDate, today).Where(game => used.Add(key(game))).Take(4).ToList();
            return new(feature, leaving, coming);
        }

        // Microsoft uses dates in year 9998 for entries with no announced date.
        internal static DateOnly? UpcomingDate(DateOnly? date, DateOnly today) =>
            date is DateOnly day && day >= today && day.Year < 9998 ? day : null;

        internal static IOrderedEnumerable<T> OrderComingSoon<T>(IEnumerable<T> games, Func<T, DateOnly?> date, DateOnly today) =>
            games.OrderBy(game => UpcomingDate(date(game), today) ?? DateOnly.MaxValue);

        internal static int? Discount(decimal? price, decimal? regular) =>
            price is decimal sale && sale > 0 && regular is decimal full && full > sale
                ? (int)Math.Round((1 - sale / full) * 100, MidpointRounding.AwayFromZero) : null;
    }
}
