using TabletUILib;

namespace Grippy;

// The settings app on the tablet (TabletUILib, optional).
internal static class TabletApp
{
    // A bubble of its own on the tablet, with the mod's icon (the text shows if the picture can't).
    public static void Add() => TabletUI.Wheel.App("Grippy", "GRIP", Home).Image("Grippy.Tablet.png", "Grippy");

    private static Page Home()
    {
        var page = new Page("GRIPPY", Settings.Enabled.Value ? "Sliding grip is on" : "Sliding grip is off")
            .Toggle("Sliding grip", Settings.Enabled)
            .Choice("Slide with", Settings.Input)
            .Text(Describe(Settings.Input.Value));
        if (Settings.Input.Value == SlideInput.Loosen) page.Slider("Loosen below", Settings.LoosenBelow, 0.2f, 0.9f, 0.05f);
        page.Choice("Slide", Settings.Mode);
        if (Settings.Mode.Value == SlideMode.Gravity)
            page.Slider("Friction", Settings.Friction, 0f, 8f, 0.5f).Slider("Gravity", Settings.Gravity, 0f, 2f, 0.1f);
        return page
            .Toggle("Haptics", Settings.Haptics)
            .Text("Input now", Inputs.Describe())
            .Toggle("Debug log", Settings.Debug);
    }

    private static string Describe(SlideInput input) => input switch
    {
        SlideInput.Press => "Hold the toggle-grab button (Index: press the trackpad)",
        SlideInput.DoubleTap => "Double-tap the trigger; hold the second press, or tap to let it slide",
        _ => "Relax your grip part-way while holding",
    };
}
