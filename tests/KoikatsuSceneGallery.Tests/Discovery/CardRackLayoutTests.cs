using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class CardRackLayoutTests
{
    [Theory]
    [InlineData(DiscoveryHandPreset.FiveCardPoker, 5)]
    [InlineData(DiscoveryHandPreset.UnoHand, 7)]
    [InlineData(DiscoveryHandPreset.RummyTen, 10)]
    [InlineData(DiscoveryHandPreset.PokerSuit, 13)]
    [InlineData(DiscoveryHandPreset.TaiwanMahjong, 16)]
    public void DiscoveryHandPreset_MapsExpectedCardCounts(DiscoveryHandPreset preset, int expected)
        => Assert.Equal(expected, preset.CardCount());

    [Theory]
    [InlineData(-1, DiscoveryHandPreset.PokerSuit)]
    [InlineData(0, DiscoveryHandPreset.FiveCardPoker)]
    [InlineData(1, DiscoveryHandPreset.UnoHand)]
    [InlineData(2, DiscoveryHandPreset.RummyTen)]
    [InlineData(3, DiscoveryHandPreset.PokerSuit)]
    [InlineData(4, DiscoveryHandPreset.TaiwanMahjong)]
    [InlineData(99, DiscoveryHandPreset.PokerSuit)]
    public void DiscoveryHandPreset_FromIndexHandlesValidAndOutOfRangeValues(int index, DiscoveryHandPreset expected)
        => Assert.Equal(expected, DiscoveryHandPresetExtensions.FromIndex(index));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(16)]
    public void ComputeTierSizes_RespectsTierCountSumAndBackToFrontOrdering(int count)
    {
        var tiers = CardRackLayout.ComputeTierSizes(count);
        if (count == 0)
        {
            Assert.Empty(tiers);
            return;
        }

        Assert.Equal(count, tiers.Sum());
        var expectedTiers = count switch
        {
            <= 5 => 1,
            <= 10 => 2,
            _ => 3,
        };
        Assert.Equal(expectedTiers, tiers.Length);

        for (var i = 1; i < tiers.Length; i++)
            Assert.True(tiers[i - 1] >= tiers[i], $"Back tier {i - 1} ({tiers[i - 1]}) should hold >= front tier {i} ({tiers[i]}).");
    }

    [Theory]
    [InlineData(11)]
    [InlineData(23)]
    [InlineData(42)]
    [InlineData(99)]
    public void CardRackLayout_Property_FitsBoundsOrdersZAndSeparatesDeck(int seed)
    {
        var rng = new Random(seed);
        int[] handSizes = [1, 3, 5, 7, 10, 13, 16];

        for (var i = 0; i < 20; i++)
        {
            var count = handSizes[rng.Next(handSizes.Length)];
            double width = rng.Next(480, 2560);
            double height = rng.Next(360, 1440);

            var layout = CardRackLayout.Compute(count, width, height);

            Assert.Equal(count, layout.Slots.Count);
            Assert.True(layout.CardWidth > 0);
            Assert.True(layout.CardHeight > 0);
            Assert.NotEmpty(layout.Rails);

            foreach (var slot in layout.Slots)
            {
                Assert.True(slot.Width > 0 && slot.Height > 0);
                Assert.InRange(slot.X, 0, width - slot.Width + 0.01);
                Assert.InRange(slot.Y, 0, height - slot.Height + 0.01);
                Assert.True(slot.ZIndex > CardRackLayout.BackplateZ);
                Assert.True(slot.ZIndex < CardRackLayout.SettlingZ);
            }

            foreach (var rail in layout.Rails)
            {
                Assert.True(rail.Bounds.Width > 0 && rail.Bounds.Height > 0);
                Assert.InRange(rail.Bounds.X, 0, width - rail.Bounds.Width + 0.01);
                Assert.InRange(rail.Bounds.Bottom, 0, height + 0.01);
                Assert.True(rail.ZIndex < CardRackLayout.SettlingZ);
                Assert.True(rail.ZIndex < CardRackLayout.LiftedZ);

                var sameTierSlots = layout.Slots.Where(s => s.Tier == rail.Tier).ToArray();
                Assert.All(sameTierSlots, s =>
                {
                    Assert.True(s.ZIndex < rail.ZIndex,
                        $"Slot tier {s.Tier} Z={s.ZIndex} must sit behind its rail Z={rail.ZIndex}.");
                    Assert.True(s.Bottom <= rail.Bounds.Bottom + 0.01,
                        $"Slot bottom {s.Bottom:F1} extends past tier {rail.Tier} rail bottom {rail.Bounds.Bottom:F1}.");
                });

                var tierMinX = sameTierSlots.Min(s => s.X);
                var tierMaxX = sameTierSlots.Max(s => s.X + s.Width);
                Assert.True(rail.Bounds.Width <= (tierMaxX - tierMinX) + 32.0,
                    $"Tier {rail.Tier} rail width {rail.Bounds.Width:F1} should fit tier span {tierMaxX - tierMinX:F1}.");

                var frontTierSlots = layout.Slots.Where(s => s.Tier > rail.Tier);
                Assert.All(frontTierSlots, s => Assert.True(s.ZIndex > rail.ZIndex,
                    $"Front tier {s.Tier} slot Z={s.ZIndex} must sit in front of back rail Z={rail.ZIndex}."));
            }

            var frontRail = layout.Rails[^1].Bounds;
            Assert.True(layout.DeckBounds.Width > 0 && layout.DeckBounds.Height > 0);
            Assert.InRange(layout.DeckBounds.Width / layout.DeckBounds.Height, 1.5, 2.0);
            Assert.InRange(layout.DeckBounds.X, 0, width - layout.DeckBounds.Width + 0.01);
            Assert.InRange(layout.DeckBounds.Bottom, 0, height + 0.01);
            Assert.True(layout.DeckBounds.Y >= frontRail.Bottom - 0.01,
                $"Deck top {layout.DeckBounds.Y:F1} overlaps front rail bottom {frontRail.Bottom:F1} on {width}x{height} ({count} cards).");
        }
    }
}
