using TabletUILib;

namespace Grippy;

// The settings app on the tablet (TabletUILib, optional).
internal static class TabletApp
{
    public static void Add() => TabletUI.AddApp("Grippy", "GRIP", Home);

    private static Page Home()
    {
        var page = new Page("GRIPPY", Settings.Enabled.Value ? "Sliding grip is on" : "Sliding grip is off")
            .Toggle("Sliding grip", Settings.Enabled)
            .Choice("Slide with", Settings.Input)
            .Text(Describe(Settings.Input.Value));
        if (Settings.Input.Value == SlideInput.Loosen) page.Slider("Loosen below", Settings.LoosenBelow, 0.2f, 0.9f, 0.05f);
        return page
            .Slider("Friction", Settings.Friction, 0f, 8f, 0.5f)
            .Slider("Gravity", Settings.Gravity, 0f, 2f, 0.1f)
            .Text("Input now", Inputs.Describe());
    }

    private static string Describe(SlideInput input) => input switch
    {
        SlideInput.Press => "Hold the toggle-grab button (Index: press the trackpad)",
        SlideInput.DoubleTap => "Double-tap the trigger; hold the second press, or tap to let it slide",
        _ => "Relax your grip part-way while holding",
    };
}
