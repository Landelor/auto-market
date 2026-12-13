# AutoMarket (WIP)

> **This repo's custom plugin feed has moved.** If you installed AutoMarket
> from `https://raw.githubusercontent.com/Landelor/auto-market/master/pluginmaster.json`,
> remove that URL from Dalamud's Custom Plugin Repositories and add
> `https://raw.githubusercontent.com/Landelor/plugin-repo/main/pluginmaster.json`
> instead — all of Landelor's plugins (AutoMarket, KaySquadron, StockTracker,
> CopeSeetheMeld) are now served from that one unified repo.

AutoMarket is a Dalamud plugin that lists current Universalis offers for an item across your entire region, then asks Lifestream to take you to the chosen world's market board and purchase that listing. Since patch 7.57 made data-center travel seamless, AutoMarket always searches region-wide instead of offering a separate "current DC" scope.

## Requirements

- Dalamud API 15 / .NET 10
- [Lifestream](https://github.com/NightmareXIV/Lifestream) (required)
- [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) (optional)

AutoMarket checks these dependencies when it loads.

## Use

1. Run `/automarket` or `/am Item Name`.
2. Choose an item, optionally filter to **HQ only** or **NQ only**.
3. Set a target quantity, maximum unit price, and optional total budget.
4. Add one or more item plans to the cart, then start the grouped world route; or use **Travel + buy** for one stack.
5. If Allagan Tools is installed and enabled, AutoMarket subtracts what you already hold in your own inventory/saddlebags and your retainers (including retainer market listings) from the target quantity before planning what to buy.
6. AutoMarket buys whole stacks, uses equal-or-cheaper live fallbacks with matching HQ/NQ quality, and stops when the (remaining) target or budget is reached.
7. Every purchase checks live gil and free inventory space, shows progress, and is saved to purchase history after server confirmation.

Universalis data is crowdsourced and can be stale, since it only knows what other players' clients have recently uploaded. AutoMarket keeps its own local cache of listings it has personally seen on a live market board (while you browse, or mid-purchase) and prefers that over a Universalis report for the same world/item when it's newer; the "Updated" column is green when a row is live-verified this way, and fades from gray to amber to red as a plain Universalis report gets older. AutoMarket never buys above the planned unit price or budget. Because market listings are sold as whole stacks, the final stack can exceed the requested target quantity.

## Source layout

- `Plugin.cs`: Dalamud services, plugin lifecycle, current location, and Lifestream travel.
- `Plugin.Purchases.cs`: purchase queue, budgets, progress, and history.
- `Plugin.MarketBoard.cs`: in-game market search, live validation, retries, and purchase requests.
- `Plugin.MarketCache.cs`: local cache of live-verified listings, merged against Universalis results.
- `MarketClient.cs`: Universalis HTTP client and response mapping.
- `MarketModels.cs` / `PurchasePlanner.cs`: shared records and quantity-first planning.
- `Windows/MainWindow*.cs`: main UI, search UI, and shopping/history UI.

## Installation

1. Open the Dalamud Settings menu using the button at the bottom of the Plugin Installer, or type `/xlsettings` in chat.
2. Open the **Experimental** tab.
3. Under **Custom Plugin Repositories**, paste this URL into the empty box at the bottom:

   ```text
   https://raw.githubusercontent.com/Landelor/auto-market/master/pluginmaster.json
   ```

4. Click the **+** button.
5. Click **Save and Close**.
6. Open the Plugin Installer, search for **AutoMarket**, and install it.

AutoMarket requires [Lifestream](https://github.com/NightmareXIV/Lifestream) to be installed and enabled. [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) is optional; install and enable it to have target quantities account for what you already own.
