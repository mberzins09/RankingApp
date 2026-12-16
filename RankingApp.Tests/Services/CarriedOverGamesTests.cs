using RankingApp.Core.Models;
using RankingApp.Core.Services;

namespace RankingApp.Tests.Services
{
    /// <summary>
    /// Based on event 1911: groups of 6 + 5, then top 3 of both groups in a new group of 6 - the games of players from
    /// the same first group are carried over (no started_at / ended_at, same result) and must not be rated again.
    /// </summary>
    public class CarriedOverGamesTests
    {
        private static readonly APIGamePlayer Martins = new() { Id = 7473, Name = "Mārtiņš", Surname = "Bērziņš" };
        private static readonly APIGamePlayer Juris = new() { Id = 7558, Name = "Juris", Surname = "Mičulis" };
        private static readonly APIGamePlayer Vladislavs = new() { Id = 7867, Name = "Vladislavs", Surname = "Vlasovs" };
        private static readonly APIGamePlayer Vitalijs = new() { Id = 8009, Name = "Vitālijs", Surname = "Tarhanovs" };

        private const string Played = "2026-12-05T17:20:00.000000Z";

        private static APINetGame G(int id, APIGamePlayer p1, APIGamePlayer p2, string s1, string s2, string? endedAt,
            int groupId, string status = "finished") => new()
        {
            Id = id,
            GameType = "singles",
            Status = status,
            Player1 = p1,
            Player2 = p2,
            Player1Score = s1,
            Player2Score = s2,
            Winner = s1 == "W" || (int.TryParse(s1, out int a) && int.TryParse(s2, out int b) && a > b) ? p1 : p2,
            EndedAt = endedAt,
            GroupId = groupId
        };

        private static List<APINet> Nets() =>
        [
            new APINet
            {
                Id = 4899, Order = 1,
                Groups =
                [
                    new APINetGroup
                    {
                        Id = 7224, GroupNumber = 2,
                        Games =
                        [
                            G(195230, Vladislavs, Martins, "3", "2", Played, 7224),
                            G(195233, Juris, Martins, "3", "0", Played, 7224),
                            G(195235, Juris, Vladislavs, "3", "1", Played, 7224)
                        ]
                    }
                ]
            },
            new APINet
            {
                Id = 5205, Order = 2,
                Groups =
                [
                    new APINetGroup
                    {
                        Id = 7225, GroupNumber = 1,
                        Players =
                        [
                            new() { Id = 7558, Name = "Juris", Surname = "Mičulis", Position = 1 },
                            new() { Id = 7473, Name = "Mārtiņš", Surname = "Bērziņš", Position = 2 },
                            new() { Id = 7867, Name = "Vladislavs", Surname = "Vlasovs", Position = 3 },
                            new() { Id = 8009, Name = "Vitālijs", Surname = "Tarhanovs", Position = 4 }
                        ],
                        Games =
                        [
                            // carried over: no timestamps, same result (players may be swapped)
                            G(195333, Vladislavs, Martins, "3", "2", null, 7225),
                            G(195328, Martins, Juris, "0", "3", null, 7225),
                            G(195325, Juris, Vladislavs, "3", "1", null, 7225),
                            // real games of the new group
                            G(195320, Vitalijs, Martins, "3", "0", "2026-12-05T17:41:12.000000Z", 7225),
                            // walkover - has a winner, not played
                            G(195399, Vitalijs, Juris, "W", "0", null, 7225, status: "walkover")
                        ]
                    }
                ]
            }
        ];

        private static MonthRanking Ranking()
        {
            var ranking = new MonthRanking { Year = 2026, Month = 12 };
            foreach (var (p, points) in new[] { (Martins, 400), (Juris, 450), (Vladislavs, 420), (Vitalijs, 430) })
                ranking.ByKey[NameNormalizer.NormalizeKey($"{p.Name}{p.Surname}")] = new PlayerDB
                {
                    Name = p.Name, Surname = p.Surname, Points = points, Gender = "M"
                };
            return ranking;
        }

        [Fact]
        public void FromNets_FindsOnlyCopiesOfEarlierGroupGames()
        {
            var carried = CarriedOverGames.FromNets(Nets());

            Assert.Equal([195325, 195328, 195333], carried.Order());
        }

        [Fact]
        public void FromNets_PlayedAgainWithTimestamps_IsNotACopy()
        {
            var nets = Nets();
            nets[1].Groups![0].Games![0].EndedAt = Played;

            Assert.DoesNotContain(195333, CarriedOverGames.FromNets(nets));
        }

        [Fact]
        public void FromNets_DifferentResult_IsNotACopy()
        {
            var nets = Nets();
            nets[1].Groups![0].Games![0].Player2Score = "1";

            Assert.DoesNotContain(195333, CarriedOverGames.FromNets(nets));
        }

        [Fact]
        public void CalculateRatingChanges_SkipsCarriedOverGamesAndWalkovers()
        {
            var ratings = EventResultsBuilder.CalculateRatingChanges(Nets(), Ranking(), "0.50");

            Assert.True(ratings.ByGame.ContainsKey(195230));
            Assert.True(ratings.ByGame.ContainsKey(195320));
            Assert.False(ratings.ByGame.ContainsKey(195333));
            Assert.False(ratings.ByGame.ContainsKey(195328));
            Assert.False(ratings.ByGame.ContainsKey(195399));

            // Total of Mārtiņš = his three real games only
            int expected = ratings.ByGame[195230].Player2 + ratings.ByGame[195233].Player2 + ratings.ByGame[195320].Player2;
            Assert.Equal(expected, ratings.TotalByKey["martinsberzins"]);
        }

        [Fact]
        public void BuildGroupTable_CarriedOverCell_HasStarAndNoRating()
        {
            var nets = Nets();
            var ratings = EventResultsBuilder.CalculateRatingChanges(nets, Ranking(), "0.50");
            var carried = CarriedOverGames.FromNets(nets);

            var table = EventResultsBuilder.BuildGroupTable("Stage 2", nets[1].Groups![0], ratings, carriedOver: carried);

            // Row 2 = Mārtiņš, column 1 = Juris
            var vsJuris = table.Rows[1].Cells[0];
            Assert.Equal("0:3*", vsJuris.Score);
            Assert.True(vsJuris.IsCarriedOver);
            Assert.Null(vsJuris.RatingChange);

            // Column 4 = Vitālijs - a real game
            var vsVitalijs = table.Rows[1].Cells[3];
            Assert.Equal("0:3", vsVitalijs.Score);
            Assert.NotNull(vsVitalijs.RatingChange);
        }

        [Fact]
        public void RemoveCarriedOverGroupGames_SinglesEndpoint_DropsCopies()
        {
            List<APIGame> games =
            [
                new() { Id = 195230, Player1 = Vladislavs, Player2 = Martins, Player1Score = "3", Player2Score = "2", EndedAt = Played, GroupId = 7224 },
                new() { Id = 195233, Player1 = Juris, Player2 = Martins, Player1Score = "3", Player2Score = "0", EndedAt = Played, GroupId = 7224 },
                new() { Id = 195333, Player1 = Vladislavs, Player2 = Martins, Player1Score = "3", Player2Score = "2", GroupId = 7225 },
                new() { Id = 195328, Player1 = Martins, Player2 = Juris, Player1Score = "0", Player2Score = "3", GroupId = 7225 },
                new() { Id = 195320, Player1 = Vitalijs, Player2 = Martins, Player1Score = "3", Player2Score = "0", EndedAt = Played, GroupId = 7225 }
            ];

            var kept = TeamsGamesCollector.RemoveCarriedOverGroupGames(games).Select(g => g.Id).Order();

            Assert.Equal([195230, 195233, 195320], kept);
        }
    }
}
