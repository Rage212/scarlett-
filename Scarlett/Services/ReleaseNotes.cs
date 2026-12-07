using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>One changelog bullet. Title is the bold lead-in without its closing punctuation, or null when the bullet has none.</summary>
    internal sealed record ReleaseNote(string? Title, string Body);

    /// <summary>One release's notes. Version is null for the "Unreleased" section.</summary>
    internal sealed record ReleaseSection(Version? Version, IReadOnlyList<ReleaseNote> Notes);

    /// <summary>
    /// Reads Scarlett's own CHANGELOG.md into plain-text notes for the "Scarlett updated" screen.
    /// Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class ReleaseNotes
    {
        private static readonly Regex Link = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant);
        private static readonly Regex Bold = new(@"\*\*(.+?)\*\*", RegexOptions.CultureInvariant);
        private static readonly Regex Code = new(@"`([^`]*)`", RegexOptions.CultureInvariant);
        private static readonly Regex Space = new(@"\s+", RegexOptions.CultureInvariant);
        /// <summary>
        /// The end of a sentence: a full stop, exclamation or question mark, then a space and something a sentence starts
        /// with (a capital, a digit, an opening quote or bracket). "Oye.5ive", "0.1.9" and "e.g. something" don't end one.
        /// </summary>
        private static readonly Regex SentenceEnd = new(@"[.!?](?=\s+[\p{Lu}\d""“‘'(])", RegexOptions.CultureInvariant);

        /// <summary>A lead shorter than this takes the next sentence too, so a card doesn't say only "Off by default."</summary>
        private const int ShortLead = 40;

        /// <summary>Every section of the changelog in file order (newest first), Unreleased included. Sections with no bullets are left out.</summary>
        internal static IReadOnlyList<ReleaseSection> Parse(string markdown)
        {
            var sections = new List<ReleaseSection>();
            if (string.IsNullOrEmpty(markdown)) return sections;

            bool inSection = false;
            Version? version = null;
            var notes = new List<ReleaseNote>();
            StringBuilder? bullet = null;
            bool nested = false;

            void EndBullet()
            {
                if (bullet != null && ToNote(bullet.ToString(), nested) is { } note) notes.Add(note);
                bullet = null;
                nested = false;
            }

            void EndSection()
            {
                EndBullet();
                if (inSection && notes.Count > 0) sections.Add(new ReleaseSection(version, notes));
                notes = new List<ReleaseNote>();
                inSection = false;
            }

            foreach (var raw in markdown.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    EndSection();
                    inSection = TryReadHeading(line[3..], out version);
                    continue;
                }
                if (!inSection) continue;

                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    EndBullet();
                    bullet = new StringBuilder(line[2..]);
                }
                else if (bullet != null && line.Length > 0 && char.IsWhiteSpace(line[0]) && line.Trim().Length > 0)
                {
                    var text = line.Trim();
                    if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal)) nested = true;
                    // Lines after a sub-bullet belong to it, so they go too.
                    if (!nested) bullet.Append(' ').Append(text);
                }
                else
                {
                    // A blank line, a ### heading or a paragraph ends the bullet.
                    EndBullet();
                }
            }
            EndSection();
            return sections;
        }

        /// <summary>
        /// The sections newer than <paramref name="after"/> and no newer than <paramref name="upTo"/>, newest first.
        /// With includeUnreleased, the Unreleased section (if it has notes) comes first.
        /// </summary>
        internal static IReadOnlyList<ReleaseSection> Between(string markdown, Version after, Version upTo, bool includeUnreleased = false)
        {
            var from = Normalize(after);
            var to = Normalize(upTo);
            var all = Parse(markdown);
            var result = new List<ReleaseSection>();
            if (includeUnreleased) result.AddRange(all.Where(s => s.Version == null).Take(1));
            result.AddRange(all
                .Where(s => s.Version != null && s.Version > from && s.Version <= to)
                .OrderByDescending(s => s.Version));
            return result;
        }

        /// <summary>
        /// The start of a note's body for a card on the update screen: its first sentence, or the first two when the first
        /// is short. A body with no sentence break comes back whole.
        /// </summary>
        internal static string Lead(string body)
        {
            var text = body.Trim();
            var ends = SentenceEnd.Matches(text);
            if (ends.Count == 0) return text;
            int end = ends[0].Index + 1;
            if (end < ShortLead && ends.Count > 1) end = ends[1].Index + 1;
            return text[..end];
        }

        /// <summary>"Unreleased", or a three-part version followed by anything (the date).</summary>
        private static bool TryReadHeading(string heading, out Version? version)
        {
            version = null;
            var text = heading.Trim();
            if (text.Equals("Unreleased", StringComparison.OrdinalIgnoreCase)) return true;

            var token = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (token == null || token.Count(c => c == '.') != 2 || !Version.TryParse(token, out var parsed)) return false;
            version = Normalize(parsed);
            return true;
        }

        private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

        private static ReleaseNote? ToNote(string text, bool droppedNested)
        {
            text = text.Trim();
            if (droppedNested && text.EndsWith(':')) text = text[..^1] + ".";

            string? title = null;
            if (text.StartsWith("**", StringComparison.Ordinal))
            {
                int close = text.IndexOf("**", 2, StringComparison.Ordinal);
                if (close > 2 && text[close - 1] == '.')
                {
                    title = Plain(text[2..(close - 1)]);
                    text = text[(close + 2)..];
                }
            }

            var body = Plain(text);
            if (string.IsNullOrEmpty(title) && body.Length == 0) return null;
            return new ReleaseNote(string.IsNullOrEmpty(title) ? null : title, body);
        }

        /// <summary>Removes bold, code and link markup and collapses whitespace.</summary>
        private static string Plain(string text)
        {
            text = Link.Replace(text, "$1");
            text = Code.Replace(text, "$1");
            text = Bold.Replace(text, "$1");
            return Space.Replace(text, " ").Trim();
        }
    }
}
