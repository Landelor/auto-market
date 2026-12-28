using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;

namespace AutoMarket.Windows;

public sealed partial class MainWindow
{
    /// <summary>
    /// Search tab: look up a single item, tune quality/quantity/budget filters, run a
    /// Universalis search, and act on individual listings - ADT-style section split out of the
    /// old single scrolling view so this tab holds only the one-item-at-a-time workflow.
    /// </summary>
    private void DrawSearchTab()
    {
        var dependenciesReady = plugin.GetPluginState(Plugin.TravelPlugin).Loaded;

        ImGui.Text("Item");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##AutoMarketItem", ref searchText, 128))
        {
            searchCancellation?.Cancel();
            selectedItem = null;
            listings.Clear();
            RefreshMatches();
        }

        ItemChoice? chosenItem = null;
        foreach (var match in matches)
        {
            if (ImGui.Selectable($"{match.Name}##{match.Id}"))
            {
                chosenItem = match;
                break;
            }
        }

        if (chosenItem is { } chosen)
        {
            selectedItem = chosen;
            searchText = chosen.Name;
            matches.Clear();
            listings.Clear();
            status = $"Selected {chosen.Name}.";
        }

        DrawSearchOptions();

        if (selectedItem is { } item && searchTask is null && ImGui.Button("Search all listings"))
            StartSearch(item);

        if (searchTask is not null)
            ImGui.Text("Checking Universalis...");

        ImGui.Separator();
        ImGui.TextWrapped(status);

        // Re-merge against the live cache every draw (cheap - no network call) so a listing we
        // personally verify *after* this search already ran - e.g. via a Travel+buy purchase, or
        // by browsing the live board manually while this tab stays open - replaces the stale
        // Universalis snapshot immediately, instead of only ever refreshing on the next explicit
        // "Search all listings" click.
        if (listings.Count > 0 && selectedItem is { } liveMergeItem)
            listings = plugin.MergeWithCache(liveMergeItem.Id, listings);

        var visibleListings = listings.Where(MatchesQuality).ToList();
        if (listings.Count > 0)
        {
            ImGui.Text($"Showing {visibleListings.Count:N0} of {listings.Count:N0} listings, cheapest first.");
            if (selectedItem is { } selected && ImGui.Button("Add optimized plan to list"))
                AddToCart(selected, visibleListings);
            ImGui.SameLine();
            ImGui.TextDisabled("Cart purchases whole stacks and may exceed the target on the final stack.");
            ImGui.TextDisabled("Updated: green = verified live in your own client; gray/amber/red = how old the Universalis report is.");
            DrawListings(visibleListings, dependenciesReady);
        }
    }

    private void DrawSearchOptions()
    {
        var region = plugin.CurrentRegion;
        ImGui.Text(region is not null
            ? $"Search scope: entire {region} region (DC travel is seamless as of patch 7.57)."
            : "Search scope: entire region (log in to a supported region to search).");

        ImGui.Text("Quality");
        if (ImGui.RadioButton("Any##Quality", qualityFilter == QualityFilter.Any))
            qualityFilter = QualityFilter.Any;
        ImGui.SameLine();
        if (ImGui.RadioButton("HQ only##Quality", qualityFilter == QualityFilter.Hq))
            qualityFilter = QualityFilter.Hq;
        ImGui.SameLine();
        if (ImGui.RadioButton("NQ only##Quality", qualityFilter == QualityFilter.Nq))
            qualityFilter = QualityFilter.Nq;

        ImGui.SetNextItemWidth(180);
        if (ImGui.InputInt("Target quantity", ref targetQuantity, 1, 10))
            targetQuantity = Math.Max(1, targetQuantity);
        ImGui.SetNextItemWidth(180);
        if (ImGui.InputInt("Maximum unit price (0 = none)", ref maxUnitPrice, 100, 1000))
            maxUnitPrice = Math.Max(0, maxUnitPrice);
        ImGui.SetNextItemWidth(180);
        if (ImGui.InputInt("Maximum budget (0 = none)", ref maxBudget, 1000, 10000))
            maxBudget = Math.Max(0, maxBudget);
    }

    private void DrawListings(List<MarketQuote> visibleListings, bool dependenciesReady)
    {
        var flags = ImGuiTableFlags.Borders
            | ImGuiTableFlags.RowBg
            | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingFixedFit
            | ImGuiTableFlags.NoSavedSettings;
        if (!ImGui.BeginTable("##AutoMarketListings", 7, flags, new Vector2(0, 250)))
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Price");
        ImGui.TableSetupColumn("Quality");
        ImGui.TableSetupColumn("Stack");
        ImGui.TableSetupColumn("Total");
        ImGui.TableSetupColumn("World");
        ImGui.TableSetupColumn("Updated");
        ImGui.TableSetupColumn("Action");
        ImGui.TableHeadersRow();

        for (var index = 0; index < visibleListings.Count; index++)
        {
            var listing = visibleListings[index];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Text($"{listing.PricePerUnit:N0}");
            ImGui.TableNextColumn();
            ImGui.Text(listing.Hq ? "HQ" : "NQ");
            ImGui.TableNextColumn();
            ImGui.Text($"{listing.Quantity:N0}");
            ImGui.TableNextColumn();
            ImGui.Text($"{listing.Total:N0}");
            ImGui.TableNextColumn();
            ImGui.Text(listing.World);
            ImGui.TableNextColumn();
            var (freshnessText, freshnessColor) = FormatFreshness(listing);
            ImGui.TextColored(freshnessColor, freshnessText);
            ImGui.TableNextColumn();
            if (plugin.IsPurchasePending)
            {
                ImGui.Text("Working...");
            }
            else
            {
                if (!dependenciesReady)
                {
                    ImGui.Text("Needs MappingTheRealm");
                }
                else if (ImGui.SmallButton($"Travel + buy##{index}-{listing.World}-{listing.PricePerUnit}"))
                {
                    var error = selectedItem is { } item
                        ? plugin.TravelAndBuy(item.Id, item.Name, listing, maxUnitPrice)
                        : "Choose an item first.";
                    status = error ?? $"Travel and purchase started for {selectedItem?.Name}.";
                }

                ImGui.SameLine();
                if (ImGui.SmallButton($"Add to list##{index}-{listing.ListingId}"))
                {
                    if (selectedItem is { } item)
                        AddListingToCart(item, listing);
                }
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Retainer: {listing.RetainerName}");
        }

        ImGui.EndTable();
    }

    private void RefreshMatches()
    {
        matches.Clear();
        var term = searchText.Trim();
        if (term.Length < 2)
            return;

        matches.AddRange(items
            .Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(item => item.Name.Length)
            .Take(10));

        status = matches.Count == 0 ? "No marketable item matched that search." : "Choose an item.";
    }

    private void StartSearch(ItemChoice item)
    {
        var scope = plugin.CurrentRegion;
        if (string.IsNullOrWhiteSpace(scope))
        {
            status = "Log in to a supported region before searching.";
            return;
        }

        searchCancellation = new CancellationTokenSource();
        searchItemId = item.Id;
        listings.Clear();
        status = $"Searching {scope} for {item.Name}...";
        searchTask = plugin.MarketClient.FindListingsAsync(scope, item.Id, searchCancellation.Token);
    }

    private void FinishSearch()
    {
        if (searchTask is not { IsCompleted: true } completed)
            return;

        try
        {
            var result = completed.GetAwaiter().GetResult();
            listings = selectedItem is { } selected && searchItemId == selected.Id
                ? plugin.MergeWithCache(selected.Id, result)
                : [];
            var dataCenterCount = listings
                .Select(listing => GetDataCenter(listing.World))
                .Where(dataCenter => dataCenter != "Unknown")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            status = listings.Count == 0
                ? "Universalis returned no purchasable listings for this scope."
                : $"Found {listings.Count:N0} listings across {dataCenterCount:N0} data centers.";
        }
        catch (OperationCanceledException)
        {
            status = "Search cancelled.";
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Universalis search failed");
            status = $"Universalis search failed: {ex.Message}";
        }
        finally
        {
            searchTask = null;
            searchItemId = null;
            searchCancellation?.Dispose();
            searchCancellation = null;
        }
    }

    private bool MatchesQuality(MarketQuote listing) => qualityFilter switch
    {
        QualityFilter.Hq => listing.Hq,
        QualityFilter.Nq => !listing.Hq,
        _ => true,
    };

    private string GetDataCenter(string world) => worldDataCenters.TryGetValue(world, out var dataCenter)
        ? dataCenter
        : "Unknown";

    private static string FormatAge(long unixSeconds)
    {
        if (unixSeconds <= 0)
            return "Unknown";

        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        return age.TotalMinutes < 60
            ? $"{Math.Max(0, age.TotalMinutes):N0}m"
            : $"{Math.Max(0, age.TotalHours):N1}h";
    }

    /// <summary>
    /// Text + color for how much a listing's price can be trusted: green when we personally verified
    /// it live on a market board recently (<see cref="Plugin.MergeWithCache"/>), fading from neutral to
    /// amber to red as a plain Universalis report gets older and more likely to be stale.
    /// </summary>
    private static (string Text, Vector4 Color) FormatFreshness(MarketQuote listing)
    {
        if (listing.LiveVerified)
            return ($"Verified {FormatAge(listing.LastReviewTime)}", new Vector4(0.3f, 1f, 0.4f, 1f));

        if (listing.LastReviewTime <= 0)
            return ("Unknown", new Vector4(0.7f, 0.7f, 0.7f, 1f));

        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(listing.LastReviewTime);
        var color = age.TotalMinutes switch
        {
            <= 20 => new Vector4(0.7f, 0.7f, 0.7f, 1f),
            <= 60 => new Vector4(1f, 0.7f, 0.2f, 1f),
            _ => new Vector4(1f, 0.4f, 0.4f, 1f),
        };
        return (FormatAge(listing.LastReviewTime), color);
    }
}
