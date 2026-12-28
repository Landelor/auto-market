using Dalamud.Bindings.ImGui;

namespace AutoMarket.Windows;

public sealed partial class MainWindow
{
    private string travelCommandInput = string.Empty;
    private bool travelCommandInputLoaded;

    /// <summary>
    /// Settings tab: currently just the one travel-on-complete preference. The checkbox saves
    /// immediately on toggle (same as the header's resize-lock button); the command text box only
    /// saves on deactivation (Enter/blur), so every keystroke doesn't hit disk and a half-typed
    /// command can't get persisted mid-edit.
    /// </summary>
    private void DrawSettingsTab()
    {
        if (!travelCommandInputLoaded)
        {
            travelCommandInput = plugin.Settings.TravelCommandOnComplete;
            travelCommandInputLoaded = true;
        }

        ImGui.TextDisabled("AUTOMATION");
        ImGui.Spacing();

        var runOnComplete = plugin.Settings.RunTravelCommandOnComplete;
        if (ImGui.Checkbox("Run a MappingTheRealm command when the run completes", ref runOnComplete))
        {
            plugin.Settings.RunTravelCommandOnComplete = runOnComplete;
            plugin.SaveSettings();
        }
        ImGui.TextWrapped("Fires once a shopping route finishes on its own (not on Stop/Cancel), " +
            "letting MappingTheRealm take you to your house, an inn, a saved address, and so on.");

        ImGui.Spacing();
        ImGui.BeginDisabled(!runOnComplete);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##AutoMarketTravelCommand", "e.g. private, fc, apartment, inn, gc, or address 1",
                ref travelCommandInput, 256, ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit())
        {
            plugin.Settings.TravelCommandOnComplete = travelCommandInput.Trim();
            plugin.SaveSettings();
        }
        ImGui.EndDisabled();
        ImGui.TextDisabled("Runs /mtr followed by this text.");
    }
}
