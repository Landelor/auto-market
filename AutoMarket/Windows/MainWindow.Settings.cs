using Dalamud.Bindings.ImGui;

namespace AutoMarket.Windows;

public sealed partial class MainWindow
{
    private string lifestreamCommandInput = string.Empty;
    private bool lifestreamCommandInputLoaded;

    /// <summary>
    /// Settings tab: currently just the one Lifestream-on-complete preference. The checkbox saves
    /// immediately on toggle (same as the header's resize-lock button); the command text box only
    /// saves on deactivation (Enter/blur), so every keystroke doesn't hit disk and a half-typed
    /// command can't get persisted mid-edit.
    /// </summary>
    private void DrawSettingsTab()
    {
        if (!lifestreamCommandInputLoaded)
        {
            lifestreamCommandInput = plugin.Settings.LifestreamCommandOnComplete;
            lifestreamCommandInputLoaded = true;
        }

        ImGui.TextDisabled("AUTOMATION");
        ImGui.Spacing();

        var runOnComplete = plugin.Settings.RunLifestreamCommandOnComplete;
        if (ImGui.Checkbox("Run a Lifestream command when the run completes", ref runOnComplete))
        {
            plugin.Settings.RunLifestreamCommandOnComplete = runOnComplete;
            plugin.SaveSettings();
        }
        ImGui.TextWrapped("Fires once a shopping route finishes on its own (not on Stop/Cancel), " +
            "letting Lifestream send you home, to a housing plot, or anywhere else it supports.");

        ImGui.Spacing();
        ImGui.BeginDisabled(!runOnComplete);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##AutoMarketLifestreamCommand", "e.g. home, estate, or <aetheryte> Limsa",
                ref lifestreamCommandInput, 256, ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit())
        {
            plugin.Settings.LifestreamCommandOnComplete = lifestreamCommandInput.Trim();
            plugin.SaveSettings();
        }
        ImGui.EndDisabled();
        ImGui.TextDisabled("Sent to Lifestream.ExecuteCommand exactly as typed, with no leading slash.");
    }
}
