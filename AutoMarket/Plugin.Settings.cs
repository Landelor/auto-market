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
        public bool RunLifestreamCommandOnComplete { get; set; }
        public string LifestreamCommandOnComplete { get; set; } = string.Empty;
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
    /// on Cancel/Stop or a skipped/failed stack, per the setting's intent of "ping me when the
    /// whole run is actually done". Silently a no-op when the setting is off, the command is
    /// blank, or Lifestream rejects/can't take the IPC call (same best-effort handling as
    /// TravelToMarketBoard above).
    /// </summary>
    private void RunCompletionLifestreamCommand()
    {
        if (!Settings.RunLifestreamCommandOnComplete)
            return;

        var command = Settings.LifestreamCommandOnComplete.Trim();
        if (command.Length == 0)
            return;

        try
        {
            lifestreamCommand.InvokeAction(command);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Lifestream IPC call failed (run-complete command)");
        }
    }
}
