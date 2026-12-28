using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using MappingTheRealm.Ipc;

namespace AutoMarket;

/// <summary>
/// Travel through MappingTheRealm: World Visit, then walk to the nearest market board, then open it.
/// MappingTheRealm only moves the character, so the board interaction is done here. Everything in this
/// file runs on the framework thread; each leg's task is polled rather than awaited.
/// </summary>
public sealed partial class Plugin
{
    internal const string TravelPlugin = "MappingTheRealm";

    private readonly MappingTheRealmIpc mappingTheRealm;
    private uint[]? marketBoardIds;
    private CancellationTokenSource? travelCancellation;
    private Task? travelTask;
    private bool reachedMarketBoard;
    private DateTimeOffset reachedMarketBoardAt;
    private DateTimeOffset nextInteractAt;

    private uint[] MarketBoardIds => marketBoardIds ??= DataManager.GetExcelSheet<EObjName>(ClientLanguage.English)
        .Where(row => row.Singular.ExtractText().Equals("market board", StringComparison.OrdinalIgnoreCase))
        .Select(row => row.RowId)
        .ToArray();

    private string? CheckTravelPlugin()
    {
        var state = GetPluginState(TravelPlugin);
        if (!state.Installed)
            return "MappingTheRealm is not installed.";
        if (!state.Loaded)
            return "MappingTheRealm is installed but not enabled.";
        return mappingTheRealm.IsAvailable ? null : "MappingTheRealm is not ready yet.";
    }

    private void DriveTravel(PurchaseRequest request, DateTimeOffset now)
    {
        if (travelTask is { IsCompleted: false })
            return;

        if (travelTask is { IsCompletedSuccessfully: false } failed)
        {
            FailPurchase(failed.IsCanceled
                ? "MappingTheRealm travel was stopped."
                : $"MappingTheRealm could not finish the trip: {failed.Exception!.GetBaseException().Message}");
            return;
        }

        var onTargetWorld = string.Equals(CurrentLocation?.World, request.Quote.World, StringComparison.OrdinalIgnoreCase);
        if (!onTargetWorld)
        {
            // A finished World Visit leg that has not landed us on the world yet: wait for the game.
            if (travelTask is not null)
                return;

            var destination = DataManager.GetExcelSheet<World>().FirstOrDefault(
                world => world.IsPublic && world.Name.ExtractText().Equals(request.Quote.World, StringComparison.OrdinalIgnoreCase));
            if (destination.RowId == 0)
            {
                FailPurchase($"Unknown world: {request.Quote.World}.");
                return;
            }

            ProgressStage = $"Traveling to {request.Quote.World}";
            travelCancellation ??= new CancellationTokenSource();
            travelTask = mappingTheRealm.VisitWorldAsync(destination.RowId, travelCancellation.Token);
            return;
        }

        if (!reachedMarketBoard)
        {
            if (MarketBoardIds.Length == 0)
            {
                FailPurchase("No market board objects were found in the game data.");
                return;
            }

            ProgressStage = "Walking to the market board";
            PurchaseStatus = $"[{ProgressStage}] {request.ItemName} on {request.Quote.World}, {FormatQueueProgress()}.";
            reachedMarketBoard = true;
            travelCancellation ??= new CancellationTokenSource();
            travelTask = mappingTheRealm.PathToNearestInteractableAsync(
                MarketBoardIds, travelCancellation.Token, new MovementOptions { ReplaceOwnRoute = true });
            return;
        }

        if (reachedMarketBoardAt == default)
            reachedMarketBoardAt = now;
        else if (now - reachedMarketBoardAt > TimeSpan.FromSeconds(30))
        {
            FailPurchase("Arrived, but the market board could not be opened. Open it yourself and start again.");
            return;
        }

        if (now >= nextInteractAt)
        {
            nextInteractAt = now.AddSeconds(2);
            InteractWithMarketBoard();
        }
    }

    private unsafe void InteractWithMarketBoard()
    {
        var player = ObjectTable.LocalPlayer;
        if (player is null)
            return;

        var board = ObjectTable
            .Where(obj => obj.ObjectKind == ObjectKind.EventObj && obj.IsTargetable && MarketBoardIds.Contains(obj.BaseId))
            .OrderBy(obj => Vector3.DistanceSquared(obj.Position, player.Position))
            .FirstOrDefault();
        var targets = TargetSystem.Instance();
        if (board is null || targets == null || Vector3.Distance(board.Position, player.Position) > 8f)
            return;

        targets->InteractWithObject((GameObject*)board.Address, false);
    }

    private unsafe void CloseMarketBoard()
    {
        var results = (AtkUnitBase*)GameGui.GetAddonByName("ItemSearchResult").Address;
        if (results != null && results->IsVisible)
            results->Close(true);
        var search = (AddonItemSearch*)GameGui.GetAddonByName("ItemSearch").Address;
        if (search != null && search->AtkUnitBase.IsVisible)
            search->AtkUnitBase.Close(true);
    }

    /// <summary>Cancelling the token also stops the route MappingTheRealm is running for us.</summary>
    private void StopTravel()
    {
        try
        {
            travelCancellation?.Cancel();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "MappingTheRealm travel could not be stopped");
        }

        travelCancellation?.Dispose();
        travelCancellation = null;
        travelTask = null;
        reachedMarketBoard = false;
        reachedMarketBoardAt = default;
        nextInteractAt = default;
    }
}
