using MelonLoader;

namespace Grippy;

// How a slide is started.
public enum SlideInput
{
    // Hold the game's toggle-grab button: the trackpad press on Index (the trigger on Touch).
    Press,
    // Double-tap the trigger while holding something; hold the second press to slide, or tap it to let go of the
    // slide until the item stops or you press again.
    DoubleTap,
    // Loosen your grip part-way while still holding.
    Loosen,
}

// What moves in a slide.
public enum SlideMode
{
    // Your hand runs along the handle as you move it, and the item stays where it is.
    Hand,
    // The item slides through your hand under gravity and your hand's swing, against friction.
    Gravity,
}

// The player's own choices, in MelonPreferences (UserData/MelonPreferences.cfg, [Grippy]), also on the tablet app.
internal static class Settings
{
    public static MelonPreferences_Entry<bool> Enabled;
    public static MelonPreferences_Entry<SlideInput> Input;
    public static MelonPreferences_Entry<SlideMode> Mode;
    public static MelonPreferences_Entry<float> Friction, Gravity, LoosenBelow;
    public static MelonPreferences_Entry<bool> Haptics, Debug;

    public static void Init()
    {
        var cat = MelonPreferences.CreateCategory("Grippy");
        Enabled = cat.CreateEntry("Enabled", false, "Sliding grip on");
        Input = cat.CreateEntry("Input", SlideInput.Press, "Slide with",
            "Press: hold the toggle-grab button (Index trackpad press; Touch trigger). DoubleTap: double-tap the trigger. Loosen: relax your grip part-way.");
        Mode = cat.CreateEntry("Mode", SlideMode.Hand, "Slide",
            "Hand: your hand runs along the handle as you move it. Gravity: the item slides through your hand when you tilt or swing it.");
        Friction = cat.CreateEntry("Friction", 2.5f, "Friction",
            "How hard it is to slide, in m/s². At 2.5 a handle starts sliding when it points about 15 degrees below level.");
        Gravity = cat.CreateEntry("Gravity", 0.5f, "Gravity", "How strongly gravity pulls an item through your hand (1 is real; half feels steadier).");
        LoosenBelow = cat.CreateEntry("LoosenBelow", 0.6f, "Loosen below",
            "Loosen: the grip squeeze (0 to 1) below which a held item slides.");
        Haptics = cat.CreateEntry("Haptics", true, "Haptics", "A light rumble while the grip slides, and a tick when it stops at an end or a catch point.");
        Debug = cat.CreateEntry("Debug", false, "Debug logs");
    }
}
