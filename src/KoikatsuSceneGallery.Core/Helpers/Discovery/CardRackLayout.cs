namespace KoikatsuSceneGallery.Helpers;

public readonly record struct RackRect(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

public readonly record struct RackSlotLayout(
    int Index,
    int Tier,
    double X,
    double Y,
    double Width,
    double Height,
    double AngleDegrees,
    int ZIndex)
{
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
    public double Bottom => Y + Height;
}

public readonly record struct RackRailLayout(int Tier, RackRect Bounds, int ZIndex);

public readonly record struct CardRackLayoutResult(
    double CardWidth,
    double CardHeight,
    RackRect Backplate,
    IReadOnlyList<RackSlotLayout> Slots,
    IReadOnlyList<RackRailLayout> Rails,
    RackRect DeckBounds)
{
    public static readonly CardRackLayoutResult Empty = new(0, 0, default, [], [], default);
}

/// <summary>
/// Pure layout geometry for Random Discovery's tiered card rack and draw deck.
/// Each tier gets a fitted shelf rail aligned to that row's width and seated cleanly
/// at the bottom edge of its cards, above a 16:9 physical draw deck stack.
/// </summary>
public static class CardRackLayout
{
    public const int BackplateZ = 10;
    public const int TierZStride = 100;
    public const int RailZOffset = 80;
    public const int DeckZ = 450;
    public const int SettlingZ = 900;
    public const int LiftedZ = 1000;

    /// <summary>
    /// Computes how many cards sit on each tier, back tier first:
    /// 1 tier for &lt;= 5 cards, 2 tiers for 6..10, and 3 tiers for 11+.
    /// </summary>
    public static int[] ComputeTierSizes(int count)
    {
        if (count <= 0)
            return [];

        var tiers = count switch
        {
            <= 5 => 1,
            <= 10 => 2,
            _ => 3,
        };

        var sizes = new int[tiers];
        for (var t = 0; t < tiers; t++)
            sizes[t] = count / tiers;
        for (var t = 0; t < count % tiers; t++)
            sizes[t]++;
        return sizes;
    }

    public static CardRackLayoutResult Compute(
        int count,
        double canvasWidth,
        double canvasHeight,
        double cardAspect = 135.0 / 240.0,
        double maxCardWidth = 340.0)
    {
        if (count <= 0 || canvasWidth <= 0 || canvasHeight <= 0 || cardAspect <= 0)
            return CardRackLayoutResult.Empty;

        var tiers = ComputeTierSizes(count);
        var widest = tiers.Max();
        var step = tiers.Length == 1
            ? 0.96
            : widest <= 5 ? 0.84 : 0.78;
        var spanInCards = 1.0 + (widest - 1) * step;

        const double tierDrop = 0.62;
        const double liftHeadroom = 0.38;
        const double maxArcRatio = 0.035;
        const double rackPadX = 28.0;
        const double railHorizontalExtend = 12.0;
        const double railTopOverlap = 3.0;
        const double backRailMinHeight = 8.0;
        const double frontRailMinHeight = 16.0;
        const double deckGap = 20.0;
        const double deckBottomPad = 8.0;

        var deckHeight = Math.Clamp(canvasHeight * 0.105, 52.0, Math.Min(68.0, canvasHeight * 0.25));
        var maxExtraFrontRail = Math.Max(frontRailMinHeight - railTopOverlap, 14.0);
        var availableRackHeight = Math.Max(48.0, canvasHeight - deckHeight - deckGap - deckBottomPad - maxExtraFrontRail - 4.0);

        var rackOuterPad = Math.Min(rackPadX * 2, Math.Max(8.0, canvasWidth * 0.10));
        var byWidth = Math.Max(1.0, canvasWidth - rackOuterPad) / spanInCards;
        var tallInCards = liftHeadroom + (tiers.Length - 1) * tierDrop + 1.0 + maxArcRatio;
        var byHeight = availableRackHeight / (tallInCards * cardAspect);

        var cardWidth = Math.Min(maxCardWidth, Math.Min(byWidth, byHeight));
        cardWidth = Math.Max(16.0, cardWidth);
        if (cardWidth * spanInCards > canvasWidth - 4.0)
            cardWidth = Math.Max(8.0, (canvasWidth - 4.0) / spanInCards);

        var cardHeight = cardWidth * cardAspect;
        var liftPx = liftHeadroom * cardHeight;
        var frontMaxOffset = (tiers[^1] - 1) / 2.0;
        var frontMaxDip = Math.Min(maxArcRatio * cardHeight, frontMaxOffset * frontMaxOffset * 0.006 * cardHeight);
        var actualFrontRailHeight = Math.Max(frontRailMinHeight, Math.Ceiling(frontMaxDip) + railTopOverlap + 4.0);
        var actualFrontExtBelow = Math.Max(0.0, actualFrontRailHeight - railTopOverlap);

        var rackVisualHeight = liftPx + (tiers.Length - 1) * tierDrop * cardHeight + cardHeight + actualFrontExtBelow;
        var totalContentHeight = rackVisualHeight + deckGap + deckHeight;

        var stackTop = Math.Max(2.0, (canvasHeight - totalContentHeight) / 2.0);
        var top = stackTop + liftPx;

        var slots = new List<RackSlotLayout>(count);
        var rails = new List<RackRailLayout>(tiers.Length);

        var index = 0;
        for (var t = 0; t < tiers.Length; t++)
        {
            var tierCount = tiers[t];
            var rowWidth = cardWidth * (1.0 + (tierCount - 1) * step);
            var rowLeft = (canvasWidth - rowWidth) / 2.0;
            var rowTop = top + t * tierDrop * cardHeight;
            var baseZ = (t + 1) * TierZStride;
            double maxDipInTier = 0.0;

            for (var j = 0; j < tierCount; j++, index++)
            {
                var offset = j - (tierCount - 1) / 2.0;
                var arcDip = Math.Min(maxArcRatio * cardHeight, offset * offset * 0.006 * cardHeight);
                if (arcDip > maxDipInTier) maxDipInTier = arcDip;

                var x = Math.Clamp(rowLeft + j * step * cardWidth, 2.0, Math.Max(2.0, canvasWidth - cardWidth - 2.0));
                var y = Math.Clamp(rowTop + arcDip, 2.0, Math.Max(2.0, canvasHeight - cardHeight - deckHeight - deckGap - deckBottomPad));
                var angle = offset * 1.1;

                slots.Add(new RackSlotLayout(index, t, x, y, cardWidth, cardHeight, angle, baseZ + j));
            }

            var isFront = t == tiers.Length - 1;
            var railWidth = Math.Min(canvasWidth - 16.0, rowWidth + railHorizontalExtend * 2.0);
            var railLeft = Math.Max(4.0, (canvasWidth - railWidth) / 2.0);
            var minRailH = isFront ? frontRailMinHeight : backRailMinHeight;
            var railHeight = Math.Max(minRailH, Math.Ceiling(maxDipInTier) + railTopOverlap + 4.0);
            var railY = rowTop + cardHeight - railTopOverlap;

            rails.Add(new RackRailLayout(
                t,
                new RackRect(railLeft, railY, railWidth, railHeight),
                baseZ + RailZOffset));
        }

        var frontRail = rails[^1].Bounds;
        var widestWidth = Math.Min(canvasWidth - 16.0, cardWidth * spanInCards + railHorizontalExtend * 2.0);
        var backplateLeft = Math.Max(4.0, (canvasWidth - widestWidth) / 2.0);
        var backplateTop = Math.Min(frontRail.Y, top + cardHeight * 0.28);
        var backplate = new RackRect(backplateLeft, backplateTop, widestWidth, Math.Max(12.0, frontRail.Bottom - backplateTop));

        var deckWidth = Math.Clamp(Math.Round(deckHeight / cardAspect), 48.0, Math.Min(140.0, canvasWidth - 16.0));
        var deckX = Math.Max(4.0, (canvasWidth - deckWidth) / 2.0);
        var minDeckY = frontRail.Bottom + deckGap;
        var maxDeckY = Math.Max(minDeckY, canvasHeight - deckHeight - deckBottomPad);
        var deckY = Math.Min(maxDeckY, minDeckY);
        var clampedDeckHeight = Math.Max(24.0, Math.Min(deckHeight, canvasHeight - deckY - deckBottomPad));
        var deckBounds = new RackRect(deckX, deckY, deckWidth, clampedDeckHeight);

        return new CardRackLayoutResult(cardWidth, cardHeight, backplate, slots, rails, deckBounds);
    }
}
