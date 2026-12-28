using System;
using System.Text;
using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket;

public sealed partial class Plugin
{
    private unsafe void OnFrameworkUpdate(IFramework _)
    {
        if (pendingPurchase is not { } request)
            return;

        var now = DateTimeOffset.UtcNow;
        if (now < nextPurchaseCheck)
            return;

        nextPurchaseCheck = now.AddMilliseconds(250);
        if (awaitingPurchase)
        {
            if (purchaseConfirmed)
                CompletePurchase(now);
            else if (now - purchaseSentAt > TimeSpan.FromSeconds(15))
                FailPurchase("The server did not confirm the market purchase. The remaining route was stopped.");
            return;
        }

        if (now - request.Started > TimeSpan.FromMinutes(8))
        {
            FailPurchase("Timed out waiting for MappingTheRealm or the market board.");
            return;
        }

        try
        {
            ProcessMarketBoard(request, now);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Automatic purchase failed");
            FailPurchase("Automatic purchase failed safely. Nothing else will be attempted; check /xllog.");
        }
    }

    private unsafe void ProcessMarketBoard(PurchaseRequest request, DateTimeOffset now)
    {
        var currentWorld = CurrentLocation?.World ?? string.Empty;
        var addon = (AddonItemSearch*)GameGui.GetAddonByName("ItemSearch").Address;
        var onTargetWorld = currentWorld.Equals(request.Quote.World, StringComparison.OrdinalIgnoreCase);
        if (!listingRequestStarted && marketBoardDetectedAt == default
            && (!onTargetWorld || addon == null || !addon->AtkUnitBase.IsVisible))
        {
            DriveTravel(request, now);
            return;
        }
        if (!onTargetWorld)
            return;

        if (!PrepareLiveListingSearch(addon, request, now))
            return;

        PurchaseLiveListing(addon, request, now);
    }

    private unsafe bool PrepareLiveListingSearch(AddonItemSearch* addon, PurchaseRequest request, DateTimeOffset now)
    {
        if (!listingRequestStarted && (addon == null || !addon->AtkUnitBase.IsVisible))
            return false;

        if (marketBoardDetectedAt == default)
        {
            marketBoardDetectedAt = now;
            ProgressStage = "Opening market board";
            PurchaseStatus = $"[{ProgressStage}] Waiting for the board to finish initializing, {FormatQueueProgress()}.";
            Log.Information("Market board detected for item {ItemId}", request.ItemId);
            return false;
        }

        if (now - marketBoardDetectedAt < TimeSpan.FromSeconds(1))
            return false;

        if (!searchSubmitted)
        {
            if (!RunTextSearch(addon, request.ItemName))
                return false;

            searchSubmitted = true;
            searchAttempts = 1;
            searchResultRowIndex = 0;
            listingRequestedAt = now;
            ProgressStage = "Searching";
            PurchaseStatus = $"[{ProgressStage}] Live {request.Quote.World} market for {request.ItemName}, {FormatQueueProgress()}.";
            Log.Information("Market text search submitted for {ItemId}", request.ItemId);
            return false;
        }

        if (listingRequestStarted)
            return true;

        if (addon->ResultsList != null && searchResultRowIndex < addon->ResultsList->ListLength)
        {
            addon->ResultsList->DispatchItemEvent(searchResultRowIndex, AtkEventType.ListItemClick);
            listingRequestStarted = true;
            listingAttempts = 1;
            listingRequestedAt = now;
            ProgressStage = "Verifying live listings";
            PurchaseStatus = $"[{ProgressStage}] Checking price, quality, budget, gil, and inventory, {FormatQueueProgress()}.";
            Log.Information("Market result {Index} opened for {ItemId}", searchResultRowIndex, request.ItemId);
            return false;
        }

        var searchTimeout = searchAttempts == 1 ? TimeSpan.FromSeconds(3.5) : TimeSpan.FromSeconds(6);
        if (now - listingRequestedAt < searchTimeout)
            return false;

        if (searchAttempts == 1 && RunTextSearch(addon, request.ItemName))
        {
            searchAttempts = 2;
            searchResultRowIndex = 0;
            listingRequestedAt = now;
            Log.Information("Market text search retried for {ItemId}", request.ItemId);
            return false;
        }

        SkipCurrentPurchase("the item did not appear in the live market search.");
        return false;
    }

    private unsafe void PurchaseLiveListing(AddonItemSearch* addon, PurchaseRequest request, DateTimeOffset now)
    {
        var agent = AgentItemSearch.Instance();
        var proxy = agent == null ? null : agent->InfoProxyItemSearch;
        if (proxy == null || liveListingId == 0)
        {
            WaitForLiveListings(addon, request, now);
            return;
        }

        var listings = proxy->Listings;
        var count = Math.Min((int)proxy->ListingCount, listings.Length);
        if (count == 0 && now - listingRequestedAt < TimeSpan.FromSeconds(10))
            return;

        var match = -1;
        var priceCap = request.PriceCap > 0 ? request.PriceCap : request.Quote.PricePerUnit;
        for (var index = 0; index < count; index++)
        {
            ref var listing = ref listings[index];
            if (listing.ListingId == liveListingId
                && listing.ItemId == request.ItemId
                && request.Quote.MatchesLive(listing.UnitPrice, listing.Quantity, listing.IsHqItem, priceCap, request.FlexibleStacks))
            {
                match = index;
                break;
            }
        }

        if (match < 0)
        {
            if (now - liveListingMatchedAt < TimeSpan.FromSeconds(5))
                return;

            SkipCurrentPurchase("no safe live listing matches this purchase plan.");
            return;
        }

        ref var selected = ref listings[match];
        var totalCost = checked((long)selected.UnitPrice * selected.Quantity + selected.TotalTax);
        if (activeBudgetRemaining > 0 && totalCost > activeBudgetRemaining)
        {
            SkipCurrentPurchase($"the live stack costs {totalCost:N0} gil including tax, above the remaining {activeBudgetRemaining:N0} gil budget.");
            return;
        }

        var inventory = InventoryManager.Instance();
        if (inventory == null)
        {
            FailPurchase("Inventory information is unavailable. Nothing was purchased.");
            return;
        }
        if (inventory->GetGil() < totalCost)
        {
            FailPurchase($"Not enough gil: the live stack costs {totalCost:N0} gil including tax.");
            return;
        }
        if (inventory->GetEmptySlotsInBag() == 0)
        {
            FailPurchase("No free inventory slots are available. Nothing was purchased.");
            return;
        }

        fixed (MarketBoardListing* listing = &selected)
        {
            sentQuantity = selected.Quantity;
            sentUnitPrice = selected.UnitPrice;
            sentTax = selected.TotalTax;
            awaitingPurchase = true;
            purchaseSentAt = now;
            if (!proxy->SetLastPurchasedItem(listing) || !proxy->SendPurchaseRequestPacket())
            {
                FailPurchase("The game rejected the purchase request. Nothing was purchased.");
                return;
            }

            ProgressStage = "Waiting for purchase confirmation";
            PurchaseStatus = $"[{ProgressStage}] {selected.Quantity:N0}x {request.ItemName} at {selected.UnitPrice:N0} gil each plus {selected.TotalTax:N0} tax, {FormatQueueProgress()}.";
        }
    }

    private unsafe void WaitForLiveListings(AddonItemSearch* addon, PurchaseRequest request, DateTimeOffset now)
    {
        if (listingRetryAt != default)
        {
            if (now < listingRetryAt || addon == null || !addon->AtkUnitBase.IsVisible)
                return;

            if (addon->ResultsList == null || searchResultRowIndex >= addon->ResultsList->ListLength)
            {
                SkipCurrentPurchase("the market result disappeared before listings could be refreshed.");
                return;
            }

            liveListingId = 0;
            liveListingMatchedAt = default;
            liveOfferingsReceived = false;
            addon->ResultsList->DispatchItemEvent(searchResultRowIndex, AtkEventType.ListItemClick);
            listingRetryAt = default;
            listingRequestedAt = now;
            Log.Information("Live listing request retried for {ItemId}, result {Index}", request.ItemId, searchResultRowIndex);
            return;
        }

        var listingTimeout = listingAttempts == 1 ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(10);
        if (now - listingRequestedAt < listingTimeout)
            return;

        // The result we clicked never came back with any listing for our item - the search text
        // matched several similarly named items (e.g. "Sykon" also matching "Sykon Salad",
        // "Sykon Compote", etc.) and we most likely opened a decoy's board instead of the exact
        // item. Retrying this same row would just waste another wait on a board that can never
        // match, so move straight to the next result row instead of retrying it.
        if (!liveOfferingsReceived)
        {
            if (addon != null && addon->AtkUnitBase.IsVisible && addon->ResultsList != null
                && searchResultRowIndex + 1 < addon->ResultsList->ListLength)
            {
                searchResultRowIndex++;
                var resultAddon = (AtkUnitBase*)GameGui.GetAddonByName("ItemSearchResult").Address;
                if (resultAddon != null && resultAddon->IsVisible)
                    resultAddon->Close(true);

                listingRequestStarted = false;
                listingAttempts = 0;
                liveListingId = 0;
                liveListingMatchedAt = default;
                liveOfferingsReceived = false;
                ProgressStage = "Trying next search result";
                PurchaseStatus = $"[{ProgressStage}] Checking search result {searchResultRowIndex + 1} for {request.ItemName}, {FormatQueueProgress()}.";
                Log.Information("Market result for {ItemId} did not match; trying result index {Next}", request.ItemId, searchResultRowIndex);
                return;
            }

            SkipCurrentPurchase("the item did not appear among the live market results tried.");
            return;
        }

        // The right item's board is open (a response has mentioned our ItemId), but nothing has
        // matched our price/quality/budget plan yet - retry the same row once in case the game
        // just hadn't finished loading every listing when we first checked.
        if (listingAttempts == 1)
        {
            var resultAddon = (AtkUnitBase*)GameGui.GetAddonByName("ItemSearchResult").Address;
            if (resultAddon != null && resultAddon->IsVisible)
                resultAddon->Close(true);

            listingAttempts = 2;
            listingRetryAt = now.AddMilliseconds(300);
            ProgressStage = "Retrying live listings";
            PurchaseStatus = $"[{ProgressStage}] The first request timed out, {FormatQueueProgress()}.";
            return;
        }

        SkipCurrentPurchase("no safe live listing matches this purchase plan.");
    }

    /// <summary>
    /// Records every live offering for the pending item - including price changes on the
    /// listing we end up matching - as ground truth. Once a listing is actually verified live,
    /// the route is updated in real time to that listing's real price/quantity rather than
    /// staying pinned to the stale Universalis/cache snapshot it was planned from: a price can
    /// drift (up or down) between planning and arrival, and as long as the live price still
    /// clears the real cap (the user's own configured maximum unit price when they set one, or
    /// the originally planned price when they didn't) and the remaining budget, the route should
    /// follow what the board actually shows instead of skipping a perfectly purchasable listing.
    /// </summary>
    private void OnOfferingsReceived(IMarketBoardCurrentOfferings offerings)
    {
        var world = CurrentLocation?.World;
        if (!string.IsNullOrWhiteSpace(world))
            CacheLiveOfferings(world, offerings.ItemListings);

        if (pendingPurchase is not { } request || !listingRequestStarted)
            return;

        var priceCap = request.PriceCap > 0 ? request.PriceCap : request.Quote.PricePerUnit;
        foreach (var listing in offerings.ItemListings)
        {
            if (listing.ItemId != request.ItemId)
                continue;

            liveOfferingsReceived = true;
            var totalCost = checked((long)listing.PricePerUnit * listing.ItemQuantity + listing.TotalTax);
            if (liveListingId == 0
                && (activeBudgetRemaining <= 0 || totalCost <= activeBudgetRemaining)
                && request.Quote.MatchesLive(listing.PricePerUnit, listing.ItemQuantity, listing.IsHq, priceCap, request.FlexibleStacks))
            {
                liveListingId = listing.ListingId;
                liveListingMatchedAt = DateTimeOffset.UtcNow;
                if (listing.PricePerUnit != request.Quote.PricePerUnit || listing.ItemQuantity != request.Quote.Quantity)
                {
                    var updatedQuote = request.Quote with
                    {
                        PricePerUnit = listing.PricePerUnit,
                        Quantity = (int)listing.ItemQuantity,
                        Total = totalCost,
                        ListingId = listing.ListingId,
                        RetainerId = listing.RetainerId,
                        RetainerName = listing.RetainerName,
                        LastReviewTime = liveListingMatchedAt.ToUnixTimeSeconds(),
                        LiveVerified = true,
                    };
                    pendingPurchase = request with { Quote = updatedQuote };
                    ProgressStage = "Live price updated";
                    PurchaseStatus = $"[{ProgressStage}] {request.ItemName}: now {listing.PricePerUnit:N0} gil each (was {request.Quote.PricePerUnit:N0}), {FormatQueueProgress()}.";
                    Log.Information(
                        "Route updated live: {Item} on {World} now {Price} gil/{Quantity} (was {OldPrice} gil/{OldQuantity})",
                        request.ItemName, request.Quote.World, listing.PricePerUnit, listing.ItemQuantity, request.Quote.PricePerUnit, request.Quote.Quantity);
                }

                Log.Information("Live market response matched listing {ListingId} for {ItemId}", liveListingId, request.ItemId);
            }
        }
    }

    private void OnItemPurchased(IMarketBoardPurchase purchase)
    {
        if (pendingPurchase is not { } request || !awaitingPurchase)
            return;

        // The purchase-confirmation packet has no separate HQ flag (unlike the live listings
        // packet, which does) - FFXIV encodes an HQ item here the classic way, by adding
        // 1,000,000 to the base item ID, so a confirmed HQ purchase's CatalogId never equals
        // request.ItemId (the plain sheet ID) without normalizing it first.
        var catalogId = purchase.CatalogId >= 1_000_000 ? purchase.CatalogId - 1_000_000 : purchase.CatalogId;
        if (catalogId == request.ItemId && purchase.ItemQuantity == sentQuantity)
            purchaseConfirmed = true;
    }

    private static unsafe bool RunTextSearch(AddonItemSearch* addon, string itemName)
    {
        if (addon->SearchTextInput == null)
            return false;

        addon->SearchText.SetString(itemName);
        var encoded = Encoding.UTF8.GetBytes(itemName + '\0');
        fixed (byte* text = encoded)
            addon->SearchTextInput->SetText(text);
        addon->RunSearch(false);
        return true;
    }
}
