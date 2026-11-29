using System;
using System.Collections.Generic;

namespace AutoMarket;

internal sealed record MarketQuote(
    string World,
    long PricePerUnit,
    int Quantity,
    long Total,
    bool Hq,
    string RetainerName,
    long LastReviewTime,
    ulong ListingId,
    ulong RetainerId,
    bool LiveVerified = false)
{
    /// <summary>
    /// Whether a listing actually seen live on the board can stand in for this planned quote.
    /// <paramref name="priceCap"/> is the real ceiling to honor: the user's own configured
    /// maximum unit price when one was set (so the route can follow the market up or down in
    /// real time, within what the user already agreed to pay), or this quote's own planned
    /// price when no explicit cap was set (the original, stricter "only matches if equal or
    /// cheaper" behavior, preserved as the safe default).
    /// </summary>
    internal bool MatchesLive(uint unitPrice, uint quantity, bool hq, long priceCap, bool flexibleQuantity = false) =>
        unitPrice <= (priceCap > 0 ? priceCap : PricePerUnit)
        && (flexibleQuantity || quantity == Quantity)
        && hq == Hq;
}

internal sealed record CartOrder(
    int Id,
    uint ItemId,
    string ItemName,
    int TargetQuantity,
    long MaxBudget,
    List<MarketQuote> PlannedQuotes,
    long MaxUnitPrice = 0);

internal sealed record PurchaseHistoryEntry(
    DateTimeOffset PurchasedAt,
    uint ItemId,
    string ItemName,
    string World,
    bool Hq,
    uint Quantity,
    uint UnitPrice,
    uint Tax,
    long Total);
