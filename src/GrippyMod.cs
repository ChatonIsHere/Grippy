using System;
using System.Linq;
using MelonLoader;

[assembly: MelonInfo(typeof(Grippy.GrippyMod), "Grippy", Grippy.Build.Version, "ChatonIsHere", "https://github.com/ChatonIsHere/Grippy")]
[assembly: MelonGame("Alta", "A Township Tale")]
[assembly: MelonOptionalDependencies("TabletUILib")]

namespace Grippy;

// Sliding grip: hold a button and what you're holding slides through your hand along its handle. Client only: the
// slide is local, and the new grip is reported with the game's own drop and grab messages, so servers and other
// players need nothing installed.
public class GrippyMod : MelonMod
{
    internal static MelonLogger.Instance Log;

    private static bool IsServer { get; } =
        Environment.GetCommandLineArgs().Any(a => string.Equals(a, "/start_server", StringComparison.OrdinalIgnoreCase));

    public override void OnInitializeMelon()
    {
        Log = LoggerInstance;
        if (IsServer)
        {
            LoggerInstance.Warning("Grippy is a client mod: it does nothing on a server.");
            return;
        }
        Settings.Init();
        Inputs.Patch(HarmonyInstance);
        Slider.Patch(HarmonyInstance);
        if (RegisteredMelons.Any(m => m.Info.Name == "TabletUILib")) AddTabletApp();
        LoggerInstance.Msg($"Grippy {Build.Version}: sliding grip is {(Settings.Enabled.Value ? "on" : "off (turn it on in the Grippy settings)")}.");
    }

    // Apart, so TabletApp (and TabletUILib) only load when TabletUILib is installed.
    private static void AddTabletApp() => TabletApp.Add();

    public override void OnUpdate()
    {
        if (IsServer) return;
        try
        {
            Slider.Tick();
        }
        catch (Exception e)
        {
            LoggerInstance.Error($"slide: {e}");
            Slider.Clear();
        }
    }
}
