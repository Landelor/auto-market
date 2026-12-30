using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket;

public sealed partial class Plugin
{
    private sealed record PurchaseRequest(
        int CartId,
        uint ItemId,
        string ItemName,
        MarketQuote Quote,
        bool FlexibleStacks,
        long PriceCap,
        DateTimeOffset Started);

    private sealed class CartProgress(int targetQuantity, long maxBudget)
    {
        internal int TargetQuantity { get; } = targetQuantity;
        internal long MaxBudget { get; } = maxBudget;
        internal int PurchasedQuantity { get; set; }
        internal long Spent { get; set; }
    }

    private readonly Queue<PurchaseRequest> purchaseQueue = new();
    private readonly Dictionary<int, CartProgress> cartProgress = [];
    private readonly List<PurchaseHistoryEntry> purchaseHistory;
    private readonly string historyPath;
    private PurchaseRequest? pendingPurchase;
    private DateTimeOffset marketBoardDetectedAt;
    private bool searchSubmitted;
    private int searchAttempts;
    private int searchResultRowIndex;
    private bool listingRequestStarted;
    private int listingAttempts;
    private DateTimeOffset listingRetryAt;
    private DateTimeOffset listingRequestedAt;
    private DateTimeOffset nextPurchaseCheck;
    private ulong liveListingId;
    private DateTimeOffset liveListingMatchedAt;
    private bool liveOfferingsReceived;
    private long activeBudgetRemaining;
    private bool awaitingPurchase;
    private DateTimeOffset purchaseSentAt;
    private bool purchaseConfirmed;
    private uint sentQuantity;
    private uint sentUnitPrice;
    private uint sentTax;

    internal bool IsPurchasePending => pendingPurchase is not null || purchaseQueue.Count > 0;
    internal string PurchaseStatus { get; private set; } = string.Empty;
    internal string ProgressStage { get; private set; } = "Idle";
    internal int QueueCompleted { get; private set; }
    internal int QueueSkipped { get; private set; }
    internal int QueueTotal { get; private set; }
    internal long RouteSpent { get; private set; }
    internal IReadOnlyList<PurchaseHistoryEntry> PurchaseHistory => purchaseHistory;

    /// <summary>Listings bought this session; Universalis can keep reporting them for a while.</summary>
    internal HashSet<ulong> BoughtListingIds { get; } = [];

    /// <summary>Raised on the framework thread for each confirmed cart purchase: cart id, quantity, gil.</summary>
    internal event Action<int, int, long>? CartPurchased;

    internal unsafe string? TravelAndBuy(uint itemId, string itemName, MarketQuote quote, long priceCap = 0)
    {
        if (IsPurchasePending)
            return "A purchase is already in progress.";

        purchaseQueue.Clear();
        cartProgress.Clear();
        purchaseQueue.Enqueue(new PurchaseRequest(0, itemId, itemName, quote, false, priceCap, default));
        QueueCompleted = 0;
        QueueSkipped = 0;
        QueueTotal = 1;
        RouteSpent = 0;
        return BeginNextPurchase();
    }

    internal unsafe string? StartCart(IReadOnlyList<CartOrder> orders)
    {
        if (IsPurchasePending)
            return "A purchase is already in progress.";

        var route = orders
            .Where(order => !order.IsFilled && !order.BudgetExhausted)
            .SelectMany(order => order.PlannedQuotes.Select(quote => new PurchaseRequest(order.Id, order.ItemId, order.ItemName, quote, true, order.MaxUnitPrice, default)))
            .GroupBy(request => request.Quote.World, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group)
            .ToList();
        if (route.Count == 0)
            return "The cart has no purchasable listings within its limits.";

        purchaseQueue.Clear();
        cartProgress.Clear();
        foreach (var order in orders)
            cartProgress[order.Id] = new CartProgress(
                order.TargetQuantity - order.Purchased,
                order.MaxBudget > 0 ? order.MaxBudget - order.Spent : 0);
        foreach (var request in route)
            purchaseQueue.Enqueue(request);

        QueueCompleted = 0;
        QueueSkipped = 0;
        QueueTotal = route.Count;
        RouteSpent = 0;
        return BeginNextPurchase();
    }

    private unsafe string? BeginNextPurchase()
    {
        while (purchaseQueue.TryDequeue(out var request))
        {
            ResetPurchaseState();
            if (request.CartId != 0 && cartProgress.TryGetValue(request.CartId, out var progress))
            {
                if (progress.PurchasedQuantity >= progress.TargetQuantity || (progress.MaxBudget > 0 && progress.Spent >= progress.MaxBudget))
                {
                    QueueCompleted++;
                    continue;
                }

                activeBudgetRemaining = progress.MaxBudget > 0 ? progress.MaxBudget - progress.Spent : 0;
            }
            else
            {
                activeBudgetRemaining = 0;
            }

            var marketAddon = (AddonItemSearch*)GameGui.GetAddonByName("ItemSearch").Address;
            var marketOpen = marketAddon != null && marketAddon->AtkUnitBase.IsVisible;
            var sameWorld = string.Equals(CurrentLocation?.World, request.Quote.World, StringComparison.OrdinalIgnoreCase);
            if (!sameWorld || !marketOpen)
            {
                // The character cannot move while the market board is open (left over from the
                // previous world's purchase), so close it before travel.
                CloseMarketBoard();
                var error = CheckTravelPlugin();
                if (error is not null)
                {
                    FailPurchase(error);
                    return error;
                }
                ProgressStage = sameWorld ? "Walking to the market board" : $"Traveling to {request.Quote.World}";
            }
            else
            {
                var resultAddon = (AtkUnitBase*)GameGui.GetAddonByName("ItemSearchResult").Address;
                if (resultAddon != null && resultAddon->IsVisible)
                    resultAddon->Close(true);
                ProgressStage = "Opening market board";
            }

            pendingPurchase = request with { Started = DateTimeOffset.UtcNow };
            PurchaseStatus = $"[{ProgressStage}] {request.ItemName}: {request.Quote.PricePerUnit:N0} gil each or less, {FormatQueueProgress()}.";
            Log.Information("Purchase started: {Item} on {World}, listing {ListingId}", request.ItemName, request.Quote.World, request.Quote.ListingId);
            return null;
        }

        pendingPurchase = null;
        cartProgress.Clear();
        ProgressStage = "Completed";
        PurchaseStatus = QueueSkipped > 0
            ? $"[Completed] Purchase route finished: {QueueCompleted:N0}/{QueueTotal:N0} planned stacks processed ({QueueSkipped:N0} skipped, no safe live listing)."
            : $"[Completed] Purchase route finished: {QueueCompleted:N0}/{QueueTotal:N0} planned stacks processed.";
        RunCompletionCommand();
        return null;
    }

    internal void CancelPurchase()
    {
        purchaseQueue.Clear();
        cartProgress.Clear();
        if (awaitingPurchase)
        {
            QueueTotal = QueueCompleted + 1;
            ProgressStage = "Waiting for purchase confirmation";
            PurchaseStatus = "The remaining route was cancelled. The purchase already sent to the server cannot be cancelled; waiting for confirmation.";
            return;
        }

        pendingPurchase = null;
        ResetPurchaseState();
        ProgressStage = "Cancelled";
        PurchaseStatus = "Purchase cancelled.";
    }

    private void FailPurchase(string message)
    {
        pendingPurchase = null;
        purchaseQueue.Clear();
        cartProgress.Clear();
        ResetPurchaseState();
        ProgressStage = "Stopped";
        PurchaseStatus = message;
        Log.Warning("Purchase stopped: {Message}", message);
    }

    /// <summary>
    /// Drops the current item from the route (no safe live listing, item not found, etc.) without
    /// touching gil, inventory, or the rest of the queue, then advances to the next queued item.
    /// Unlike <see cref="FailPurchase"/>, this is for failures that are specific to this one listing.
    /// </summary>
    private unsafe void SkipCurrentPurchase(string reason)
    {
        var itemName = pendingPurchase?.ItemName ?? "the item";
        pendingPurchase = null;
        ResetPurchaseState();
        QueueSkipped++;
        QueueCompleted++;
        ProgressStage = "Skipped";
        PurchaseStatus = $"[Skipped] {itemName}: {reason}";
        Log.Warning("Purchase skipped: {Item} - {Message}", itemName, reason);
        BeginNextPurchase();
    }

    private unsafe void CompletePurchase(DateTimeOffset now)
    {
        if (pendingPurchase is not { } request)
            return;

        var total = checked((long)sentUnitPrice * sentQuantity + sentTax);
        RouteSpent += total;
        if (request.CartId != 0 && cartProgress.TryGetValue(request.CartId, out var progress))
        {
            progress.PurchasedQuantity += (int)sentQuantity;
            progress.Spent += total;
        }

        purchaseHistory.Insert(0, new PurchaseHistoryEntry(
            now,
            request.ItemId,
            request.ItemName,
            request.Quote.World,
            request.Quote.Hq,
            sentQuantity,
            sentUnitPrice,
            sentTax,
            total));
        if (purchaseHistory.Count > 200)
            purchaseHistory.RemoveRange(200, purchaseHistory.Count - 200);
        SaveHistory();

        BoughtListingIds.Add(liveListingId);
        if (request.CartId != 0)
            CartPurchased?.Invoke(request.CartId, (int)sentQuantity, total);

        QueueCompleted++;
        pendingPurchase = null;
        ResetPurchaseState();
        nextPurchaseCheck = now.AddMilliseconds(500);
        BeginNextPurchase();
    }

    private string FormatQueueProgress() => $"stack {Math.Min(QueueCompleted + 1, QueueTotal):N0}/{QueueTotal:N0}";

    private List<PurchaseHistoryEntry> LoadHistory()
    {
        try
        {
            return File.Exists(historyPath)
                ? JsonSerializer.Deserialize<List<PurchaseHistoryEntry>>(File.ReadAllText(historyPath)) ?? []
                : [];
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Purchase history could not be loaded");
            return [];
        }
    }

    private void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
            File.WriteAllText(historyPath, JsonSerializer.Serialize(purchaseHistory));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Purchase history could not be saved");
        }
    }

    private void ResetPurchaseState()
    {
        StopTravel();
        marketBoardDetectedAt = default;
        searchSubmitted = false;
        searchAttempts = 0;
        searchResultRowIndex = 0;
        listingRequestStarted = false;
        listingAttempts = 0;
        listingRetryAt = default;
        listingRequestedAt = default;
        liveListingId = 0;
        liveListingMatchedAt = default;
        liveOfferingsReceived = false;
        awaitingPurchase = false;
        purchaseSentAt = default;
        purchaseConfirmed = false;
        sentQuantity = 0;
        sentUnitPrice = 0;
        sentTax = 0;
        activeBudgetRemaining = 0;
    }
}
