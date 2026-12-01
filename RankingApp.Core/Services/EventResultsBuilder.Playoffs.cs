using RankingApp.Core.Models;

namespace RankingApp.Core.Services
{
    /// <summary>
    /// Play-off trees the API does not list yet. The API returns a losers' tree (5-8, 9-16, ...) only once one of its
    /// games is finished, but its players are known as soon as the round before is played. The trees are calculated
    /// from the results by the rule the tournament site draws them with:
    /// <list type="bullet">
    /// <item>the losers of a round with m games of the tree [s, e] play for the places [s+m, min(s+2m-1, e)];</item>
    /// <item>that tree has S = (places rounded up to a power of 2) slots, each slot takes the loser of m/S consecutive
    /// games of the round (more than 1 when byes leave fewer losers than games, e.g. 16 games with 4 real ones → 17-20);</item>
    /// <item>slots 2i and 2i+1 play game i; a slot nobody can come to (only byes) is a bye for the other player.</item>
    /// </list>
    /// </summary>
    public static partial class EventResultsBuilder
    {
        /// <summary>
        /// Nets with the missing losers' trees added (only those with at least one player known, in place order).
        /// The given nets are not changed - a net with added trees is a copy.
        /// </summary>
        public static List<APINet> CompletePlayoffs(IEnumerable<APINet>? nets) =>
            (nets ?? []).Select(CompletePlayoffs).ToList();

        private static APINet CompletePlayoffs(APINet net)
        {
            var trees = (net.EliminationTrees ?? []).ToList();

            if (trees.Count == 0 || !(net.PlayForAllPlaces || net.PlayForThirdPlace))
                return net;

            var known = trees.Where(t => t.StartPlace != null && t.EndPlace != null)
                .Select(t => (t.StartPlace!.Value, t.EndPlace!.Value)).ToHashSet();
            int mainStart = net.StartPlace ?? trees.Min(t => t.StartPlace ?? int.MaxValue);
            var added = new List<APIEliminationTree>();

            // Only the API trees: a calculated tree has no results yet, so no losers either
            foreach (var tree in trees)
            {
                if (tree.StartPlace is not int start || tree.EndPlace is not int end)
                    continue;

                foreach (var round in (tree.Rounds ?? []).OrderBy(r => r.Round))
                {
                    var games = (round.Games ?? []).OrderBy(g => g.Id).ToList();
                    int m = games.Count;
                    int from = start + m, to = Math.Min(start + 2 * m - 1, end);

                    if (m == 0 || to - from + 1 < 2 || known.Contains((from, to)))
                        continue;

                    // Without all places only the semi-final losers play on (for 3rd)
                    if (!net.PlayForAllPlaces && !(m == 2 && start == mainStart))
                        continue;

                    if (BuildLosersTree(games, from, to) is { } losers)
                    {
                        added.Add(losers);
                        known.Add((from, to));
                    }
                }
            }

            if (added.Count == 0)
                return net;

            return new APINet
            {
                Order = net.Order,
                Id = net.Id,
                Type = net.Type,
                StartPlace = net.StartPlace,
                EndPlace = net.EndPlace,
                CustomName = net.CustomName,
                UseCustomName = net.UseCustomName,
                PlayForAllPlaces = net.PlayForAllPlaces,
                PlayForThirdPlace = net.PlayForThirdPlace,
                Groups = net.Groups,
                EliminationTrees = trees.Concat(added)
                    .OrderBy(t => t.StartPlace ?? int.MaxValue)
                    .ThenByDescending(t => t.EndPlace ?? 0)
                    .ToList()
            };
        }

        /// <summary>A slot of a calculated tree: a player / pair, still unknown (Pending) or nobody ever (Empty = bye).</summary>
        private sealed record Slot(APIGamePlayer? Player, APIDoublesPair? Pair, bool Pending)
        {
            public static Slot Empty { get; } = new(null, null, false);
            public static Slot Waiting { get; } = new(null, null, true);
            public bool HasSide => Player != null || Pair != null;
        }

        private static APIEliminationTree? BuildLosersTree(List<APINetGame> source, int from, int to)
        {
            int places = to - from + 1;
            int size = 1;
            while (size < places)
                size *= 2;

            // Not the shape the site draws - better nothing than a wrong bracket
            if (source.Count < size || source.Count % size != 0)
                return null;

            int perSlot = source.Count / size;
            var slots = Enumerable.Range(0, size).Select(i => LoserSlot(source.GetRange(i * perSlot, perSlot))).ToList();

            if (!slots.Any(s => s.HasSide))
                return null;

            // Stable ids: the picker keeps its choice after a refresh; game ids are negative so no real id matches
            int treeId = -(from * 1000 + to);
            int gameId = treeId * 100;
            var tree = new APIEliminationTree { Id = treeId, StartPlace = from, EndPlace = to, Rounds = [] };

            for (int roundNr = 1; slots.Count > 1; roundNr++)
            {
                var round = new APIRound { Round = roundNr, Games = [] };
                var next = new List<Slot>();

                for (int i = 0; i < slots.Count; i += 2)
                {
                    var (a, b) = (slots[i], slots[i + 1]);
                    bool bye = (a.HasSide && b == Slot.Empty) || (b.HasSide && a == Slot.Empty);
                    var advancing = bye ? (a.HasSide ? a : b) : a == Slot.Empty && b == Slot.Empty ? Slot.Empty : Slot.Waiting;

                    round.Games!.Add(new APINetGame
                    {
                        Id = gameId++,
                        RoundNr = roundNr - 1,
                        Status = bye || advancing == Slot.Empty ? "finished" : "pending",
                        Player1 = a.Player,
                        Player1DoublesPair = a.Pair,
                        Player2 = b.Player,
                        Player2DoublesPair = b.Pair,
                        Winner = bye ? advancing.Player : null
                    });

                    next.Add(advancing);
                }

                tree.Rounds!.Add(round);
                slots = next;
            }

            return tree;
        }

        /// <summary>The loser of these games (the slot's games of the round before).</summary>
        private static Slot LoserSlot(IEnumerable<APINetGame> games)
        {
            bool pending = false;

            foreach (var game in games)
            {
                bool bothSides = Side1Key(game) != null && Side2Key(game) != null;
                bool decided = game.Status is "finished" or "walkover";

                if (bothSides && decided && WinnerOf(game) is int winner and > 0)
                    return winner == 1
                        ? new Slot(game.Player2, game.Player2DoublesPair, false)
                        : new Slot(game.Player1, game.Player1DoublesPair, false);

                // Not played yet, or its players are not known yet - a loser will come from it
                if (bothSides || !decided)
                    pending = true;
            }

            return pending ? Slot.Waiting : Slot.Empty;
        }
    }
}
