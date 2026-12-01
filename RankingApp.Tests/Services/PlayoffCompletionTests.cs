using RankingApp.Core.Models;
using RankingApp.Core.Services;

namespace RankingApp.Tests.Services
{
    public class PlayoffCompletionTests
    {
        private static APIGamePlayer P(int id) => new() { Id = id, Name = $"N{id}", Surname = $"S{id}" };

        private static int _id = 1000;

        /// <summary>Finished game won by player 1 (p2 null = bye), or not played yet when finished is false.</summary>
        private static APINetGame G(int? p1, int? p2, bool finished = true, int winner = 1) => new()
        {
            Id = _id++,
            Status = finished ? "finished" : "pending",
            Player1 = p1 is int a ? P(a) : null,
            Player2 = p2 is int b ? P(b) : null,
            Winner = !finished ? null : p2 == null ? P(p1!.Value) : p1 == null ? P(p2!.Value) : winner == 1 ? P(p1!.Value) : P(p2!.Value)
        };

        private static APINet Net(int start, int end, params (int Round, APINetGame[] Games)[] rounds) => new()
        {
            Id = 1,
            StartPlace = start,
            EndPlace = end,
            PlayForAllPlaces = true,
            EliminationTrees =
            [
                new APIEliminationTree
                {
                    Id = 10, StartPlace = start, EndPlace = end,
                    Rounds = rounds.Select(r => new APIRound { Round = r.Round, Games = r.Games.ToList() }).ToList()
                }
            ]
        };

        [Fact]
        public void QuarterFinalLosers_Make5To8_AsSoonAsOneIsKnown()
        {
            var net = Net(1, 8,
                (1, [G(1, 2), G(3, 4, finished: false), G(5, 6, winner: 2), G(7, 8)]),
                (2, [G(1, null, finished: false), G(6, 7, finished: false)]),
                (3, [G(null, null, finished: false)]));

            var trees = EventResultsBuilder.CompletePlayoffs([net])[0].EliminationTrees!;
            var t58 = Assert.Single(trees, t => t.StartPlace == 5 && t.EndPlace == 8);

            var first = t58.Rounds![0].Games!;
            Assert.Equal(2, first.Count);
            Assert.Equal(2, first[0].Player1!.Id);   // lost to 1
            Assert.Null(first[0].Player2);           // 3-4 not played yet
            Assert.Equal(5, first[1].Player1!.Id);
            Assert.Equal(8, first[1].Player2!.Id);
            Assert.Single(t58.Rounds[1].Games!);     // 5-6 final

            // Semi-final not played - no 3-4 tree; nobody lost in 5-8 yet - no 7-8 tree
            Assert.DoesNotContain(trees, t => t.StartPlace == 3);
            Assert.DoesNotContain(trees, t => t.StartPlace == 7);

            // The response itself is not changed
            Assert.Single(net.EliminationTrees!);
        }

        [Fact]
        public void FirstRoundWithByes_LosersPackedIntoTheirPlaces()
        {
            // 6 players in an 8-draw: 2 byes, 4 real games → losers play for 5-6 only
            var net = Net(1, 6,
                (1, [G(1, null), G(2, 3), G(4, null), G(5, 6, winner: 2)]),
                (2, [G(1, 2, finished: false), G(4, 6, finished: false)]),
                (3, [G(null, null, finished: false)]));

            var t56 = Assert.Single(EventResultsBuilder.CompletePlayoffs([net])[0].EliminationTrees!, t => t.StartPlace == 5);

            Assert.Equal(6, t56.EndPlace);
            var game = Assert.Single(t56.Rounds![0].Games!);
            Assert.Equal(3, game.Player1!.Id);
            Assert.Equal(5, game.Player2!.Id);
        }

        [Fact]
        public void SlotWithOnlyByes_GivesTheOtherPlayerABye()
        {
            // 7 players in an 8-draw: one bye → losers 5-7, the loser opposite the bye goes through
            var net = Net(1, 7,
                (1, [G(1, null), G(2, 3), G(4, 5), G(6, 7)]),
                (2, [G(1, 2, finished: false), G(4, 6, finished: false)]),
                (3, [G(null, null, finished: false)]));

            var t57 = Assert.Single(EventResultsBuilder.CompletePlayoffs([net])[0].EliminationTrees!, t => t.StartPlace == 5);

            var bye = t57.Rounds![0].Games![0];
            Assert.Null(bye.Player1);
            Assert.Equal(3, bye.Player2!.Id);
            Assert.Equal("finished", bye.Status);
            Assert.Equal(3, t57.Rounds[1].Games![0].Player1!.Id);   // already in the next round
        }

        [Fact]
        public void TreeAlreadyInApi_NotAddedAgain_AndNothingWithoutAllPlaces()
        {
            var net = Net(1, 4, (1, [G(1, 2), G(3, 4)]), (2, [G(1, 3, finished: false)]));
            net.EliminationTrees!.Add(new APIEliminationTree { Id = 11, StartPlace = 3, EndPlace = 4, Rounds = [] });

            Assert.Equal(2, EventResultsBuilder.CompletePlayoffs([net])[0].EliminationTrees!.Count);

            var noPlaces = Net(1, 8, (1, [G(1, 2), G(3, 4), G(5, 6), G(7, 8)]));
            noPlaces.PlayForAllPlaces = false;

            Assert.Single(EventResultsBuilder.CompletePlayoffs([noPlaces])[0].EliminationTrees!);
        }
    }
}
