using System;
using System.IO;
using System.Text.Json;

namespace AutoMarket;

public sealed partial class Plugin
{
    /// <summary>
    /// Persisted plugin-wide settings, separate from the window-only settings in
    /// Windows/MainWindow.Persistence.cs (which live on MainWindow itself) because this plugin
    /// has no Dalamud Configuration object - same plain-JSON-in-the-config-directory pattern as
    /// marketCache.json/history.json below. Mutable (not a record) so the Settings tab can bind
    /// its checkbox/text box straight to these properties instead of rebuilding the object.
    /// </summary>
    internal sealed class AutoMarketSettings
    {
        public bool RunTravelCommandOnComplete { get; set; }
        public string TravelCommandOnComplete { get; set; } = string.Empty;
        public bool SkipCraftableImports { get; set; }
        public bool RemoveFilledCartOrders { get; set; }
    }

    private readonly string settingsPath;
    internal AutoMarketSettings Settings { get; }

    private AutoMarketSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(settingsPath))
                return new AutoMarketSettings();

            return JsonSerializer.Deserialize<AutoMarketSettings>(File.ReadAllText(settingsPath)) ?? new AutoMarketSettings();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "AutoMarket settings could not be loaded");
            return new AutoMarketSettings();
        }
    }

    internal void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(Settings));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "AutoMarket settings could not be saved");
        }
    }

    /// <summary>
    /// Fired only when a route finishes on its own (BeginNextPurchase's completion branch) - not
    /// on Cancel/Stop or a skipped/failed stack. Runs "/mtr &lt;text&gt;"; a no-op when the setting is
    /// off, the text is blank, or MappingTheRealm is unavailable.
    /// </summary>
    private void RunCompletionCommand()
    {
        if (!Settings.RunTravelCommandOnComplete)
            return;

        var arguments = Settings.TravelCommandOnComplete.Trim();
        if (arguments.StartsWith("/mtr ", StringComparison.OrdinalIgnoreCase))
            arguments = arguments[5..].Trim();
        if (arguments.Length == 0)
            return;

        CloseMarketBoard();
        if (!CommandManager.ProcessCommand($"/mtr {arguments}"))
            Log.Warning("MappingTheRealm command is unavailable (run-complete command)");
    }
}
