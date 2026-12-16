using RankingApp.Core.Models;

namespace RankingApp.Core.Services
{
    /// <summary>
    /// When two players meet in a group stage and land in the same group again in a later group stage, they do not
    /// play again - the API shows the earlier result in the new group too. Such a copy is not a new game: it must not
    /// be imported or rated a second time (the results page shows it with "*").
    ///
    /// Rule (the same in the app import, the results page and MartinsWeb LgtfImportService):
    /// a group game is a carried-over copy when the same pair already has a group game in an EARLIER stage with the
    /// same result, and the copy itself was not played (no started_at / ended_at).
    /// Elimination games are always real games and are never copies or originals.
    /// </summary>
    public static class CarriedOverGames
    {
        /// <param name="Stage">Order of the stage - a copy is only looked for in earlier stages.</param>
        public sealed record Candidate(int Id, int Stage, string Side1, string Side2, string Score1, string Score2, bool HasTime);

        /// <summary>Ids of the carried-over group games of a competition-event-results response.</summary>
        public static HashSet<int> FromNets(IEnumerable<APINet>? nets)
        {
            var candidates = new List<Candidate>();
            int stage = 0;

            foreach (var net in (nets ?? []).OrderBy(n => n.Order))
            {
                foreach (var game in (net.Groups ?? []).SelectMany(g => g.Games ?? []))
                {
                    string? side1 = SideKey(game.Player1, game.Player1DoublesPair);
                    string? side2 = SideKey(game.Player2, game.Player2DoublesPair);

                    if (side1 != null && side2 != null)
                        candidates.Add(new Candidate(game.Id, stage, side1, side2, game.Player1Score?.Trim() ?? "",
                            game.Player2Score?.Trim() ?? "", HasTime(game.StartedAt, game.EndedAt)));
                }

                stage++;
            }

            return Find(candidates);
        }

        /// <summary>
        /// Ids of the carried-over games of a player's game list (singles endpoint). There is no stage order there,
        /// so the group id is used - groups of a later stage are created later and have bigger ids.
        /// Games without a group (play-offs, nested teams games) are never copies.
        /// </summary>
        public static HashSet<int> FromGames(IEnumerable<APIGame> games)
        {
            var candidates = games
                .Where(g => g.GroupId != null && g.Player1 != null && g.Player2 != null)
                .Select(g => new Candidate(g.Id, g.GroupId!.Value, PlayerKey(g.Player1!), PlayerKey(g.Player2!),
                    g.Player1Score?.Trim() ?? "", g.Player2Score?.Trim() ?? "", HasTime(g.StartedAt, g.EndedAt)));

            return Find(candidates);
        }

        public static HashSet<int> Find(IEnumerable<Candidate> groupGames)
        {
            var result = new HashSet<int>();
            var earlier = new List<Candidate>();

            foreach (var stage in groupGames.GroupBy(g => g.Stage).OrderBy(s => s.Key))
            {
                foreach (var game in stage)
                {
                    if (!game.HasTime && earlier.Any(o => SamePairAndResult(o, game)))
                        result.Add(game.Id);
                }

                earlier.AddRange(stage);
            }

            return result;
        }

        private static bool SamePairAndResult(Candidate a, Candidate b) =>
            (a.Side1 == b.Side1 && a.Side2 == b.Side2 && a.Score1 == b.Score1 && a.Score2 == b.Score2) ||
            (a.Side1 == b.Side2 && a.Side2 == b.Side1 && a.Score1 == b.Score2 && a.Score2 == b.Score1);

        private static bool HasTime(string? startedAt, string? endedAt) =>
            !string.IsNullOrEmpty(startedAt) || !string.IsNullOrEmpty(endedAt);

        private static string PlayerKey(APIGamePlayer p) =>
            p.Id > 0 ? $"p:{p.Id}" : $"n:{NameNormalizer.NormalizeKey($"{p.Name}{p.Surname}")}";

        private static string? SideKey(APIGamePlayer? player, APIDoublesPair? pair) =>
            player != null ? PlayerKey(player) : pair != null ? $"d:{pair.Id}" : null;

        /// <summary>
        /// A walkover ("W":"0", or status "walkover") has a winner but was not played - it gives no rating change.
        /// </summary>
        public static bool IsWalkover(string? status, string? score1, string? score2) =>
            status == "walkover" || !int.TryParse(score1, out _) || !int.TryParse(score2, out _);
    }
}
