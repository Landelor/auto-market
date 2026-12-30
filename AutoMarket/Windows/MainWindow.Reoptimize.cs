using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AutoMarket.Windows;

public sealed partial class MainWindow
{
    private Task<Dictionary<uint, List<MarketQuote>>>? reoptimizeTask;
    private CancellationTokenSource? reoptimizeCancellation;
    private List<int> reoptimizeIds = [];

    private bool ReoptimizeRunning => reoptimizeTask is not null;

    private bool? SelectedHq => qualityFilter switch
    {
        QualityFilter.Hq => true,
        QualityFilter.Nq => false,
        _ => null,
    };

    private void OnCartPurchased(int cartId, int quantity, long gil)
    {
        var index = cart.FindIndex(order => order.Id == cartId);
        if (index < 0)
            return;

        cart[index] = cart[index] with { Purchased = cart[index].Purchased + quantity, Spent = cart[index].Spent + gil };
        RemoveFilledOrders();
    }

    private void RemoveFilledOrders()
    {
        if (plugin.Settings.RemoveFilledCartOrders)
            cart.RemoveAll(order => order.IsFilled);
    }

    private void StartReoptimize()
    {
        var scope = plugin.CurrentRegion;
        if (string.IsNullOrWhiteSpace(scope))
        {
            status = "Log in to a supported region before re-optimizing.";
            return;
        }

        reoptimizeIds = cart.Select(order => order.Id).ToList();
        reoptimizeCancellation = new CancellationTokenSource();
        reoptimizeTask = FetchListings(scope, cart.Select(order => order.ItemId).Distinct().ToList(), reoptimizeCancellation.Token);
    }

    /// <summary>An item whose lookup fails is left out, so its existing plan is kept.</summary>
    private async Task<Dictionary<uint, List<MarketQuote>>> FetchListings(string scope, List<uint> itemIds, CancellationToken token)
    {
        var results = new Dictionary<uint, List<MarketQuote>>();
        foreach (var itemId in itemIds)
        {
            try
            {
                results[itemId] = await plugin.MarketClient.FindListingsAsync(scope, itemId, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Plugin.Log.Warning(ex, "Re-optimize search failed for {ItemId}", itemId);
            }
        }

        return results;
    }

    private void FinishReoptimize()
    {
        if (reoptimizeTask is not { IsCompleted: true } completed || plugin.IsPurchasePending)
            return;

        reoptimizeTask = null;
        reoptimizeCancellation?.Dispose();
        reoptimizeCancellation = null;
        if (!completed.IsCompletedSuccessfully)
        {
            status = "Re-optimizing failed; the cart was left unchanged.";
            return;
        }

        var used = new HashSet<ulong>(plugin.BoughtListingIds);
        var rebuilt = new List<CartOrder>();
        var updated = 0;
        var dropped = 0;
        var kept = 0;
        foreach (var order in cart)
        {
            // Added while the lookups were running: already fresh.
            if (!reoptimizeIds.Contains(order.Id))
            {
                rebuilt.Add(order);
                continue;
            }

            var remaining = order.RemainingToBuy(order.DesiredQuantity > 0 ? plugin.GetOwnedQuantity(order.ItemId) : 0);
            if (remaining == 0)
            {
                dropped++;
                continue;
            }

            var plan = new List<MarketQuote>();
            var budget = order.MaxBudget > 0 ? order.MaxBudget - order.Spent : 0;
            if (!order.BudgetExhausted && completed.Result.TryGetValue(order.ItemId, out var found))
            {
                var candidates = plugin.MergeWithCache(order.ItemId, found)
                    .Where(listing => (order.Hq is null || listing.Hq == order.Hq) && !used.Contains(listing.ListingId));
                plan = PurchasePlanner.PlanQuotes(candidates, remaining, order.MaxUnitPrice, budget);
            }

            if (plan.Count == 0)
            {
                kept++;
                rebuilt.Add(order);
                continue;
            }

            used.UnionWith(plan.Select(listing => listing.ListingId).Where(id => id != 0));
            updated++;
            rebuilt.Add(order with { TargetQuantity = remaining, MaxBudget = budget, PlannedQuotes = plan, Purchased = 0, Spent = 0 });
        }

        cart.Clear();
        cart.AddRange(rebuilt);
        status = $"Cart re-optimized: {updated:N0} re-planned, {dropped:N0} no longer needed, {kept:N0} unchanged (no listings or lookup failed).";
    }
}
