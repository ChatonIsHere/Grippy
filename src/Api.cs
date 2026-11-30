using System;

namespace Grippy;

// For other mods. Find it by name so Grippy stays optional:
//   AccessTools.TypeByName("Grippy.GrippyApi")?.GetEvent("Regrabbing")?.AddEventHandler(null, (Action<Pickup, Interactor>)OnRegrab);
public static class GrippyApi
{
    // Raised just before Grippy reports a slid grip to the server. The report goes out on the next frame, as the
    // game's own drop and grab messages for this hand and item, so anything a mod sends from this handler reaches the
    // server first. Locally nothing is dropped.
    public static event Action<Pickup, Interactor> Regrabbing;

    // Whether this hand is sliding what it holds now.
    public static bool IsSliding(Interactor hand) => Slider.IsSliding(hand);

    internal static void RaiseRegrabbing(Pickup pickup, Interactor hand)
    {
        var handlers = Regrabbing;
        if (handlers == null) return;
        foreach (Action<Pickup, Interactor> h in handlers.GetInvocationList())
        {
            try
            {
                h(pickup, hand);
            }
            catch (Exception e)
            {
                GrippyMod.Log.Error($"a Regrabbing handler failed: {e}");
            }
        }
    }
}
