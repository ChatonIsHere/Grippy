using HarmonyLib;
using UnityEngine;
using Valve.VR;

namespace Grippy;

// Reads the slide input for each hand (0 left, 1 right), and keeps the game's double-tap toggle grab from firing on
// presses that were Grippy's.
internal static class Inputs
{
    private const string PressPath = "/actions/a_township_tale/in/ToggleGrabDoubleTap";
    private const float TapGap = 0.4f, TapLength = 0.3f;
    // The game's double-tap window is a second; a press this soon after Grippy used one is Grippy's.
    private const float GameTapWindow = 1.2f;

    private sealed class Hand
    {
        public bool WasDown, Second, Free;
        public float LastTap = -10f, SecondAt, TriggerAt = -10f, MovedAt = -10f;
    }

    private static readonly Hand[] Hands = { new(), new() };
    private static SteamVR_Action_Boolean _press;
    private static bool _pressMissing;

    private static readonly AccessTools.FieldRef<SteamVRInputController, SteamVR_Input_Sources> Source =
        AccessTools.FieldRefAccess<SteamVRInputController, SteamVR_Input_Sources>("inputSource");
    private static readonly AccessTools.FieldRef<SteamVRInputController, SteamVR_Action_Boolean> ReleaseToggle =
        AccessTools.FieldRefAccess<SteamVRInputController, SteamVR_Action_Boolean>("releaseToggleGrabAction");

    public static void Patch(HarmonyLib.Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(SteamVRInputController), "PopulateInput"),
            postfix: new HarmonyMethod(typeof(Inputs), nameof(Populated)));

    // Whether this hand wants its held item to slide now. stalled: the slide has stopped (an end, or no movement).
    public static bool Wants(int hand, Controller c, bool holding, bool stalled)
    {
        var h = Hands[hand];
        var input = c.PlayerInput != null ? c.PlayerInput.RawInput : null;
        if (input == null) return false;
        switch (Settings.Input.Value)
        {
            case SlideInput.Loosen:
                return holding && input.GrabAxis < Settings.LoosenBelow.Value;
            case SlideInput.DoubleTap:
                return holding && DoubleTap(h, input.GrabAssist.State, holding, stalled);
            default:
                return holding && Pressed(hand);
        }
    }

    // The item moved under a slide just now (the next press of the toggle-grab button within a second is Grippy's).
    public static void Moved(int hand) => Hands[hand].MovedAt = Time.unscaledTime;

    private static bool DoubleTap(Hand h, bool down, bool holding, bool stalled)
    {
        float now = Time.unscaledTime;
        bool rising = down && !h.WasDown;
        h.WasDown = down;
        if (rising)
        {
            h.TriggerAt = now;
            if (h.Free)
            {
                // A press while it slides on its own catches it.
                h.Free = false;
                h.LastTap = -10f;
                return false;
            }
            if (now - h.LastTap <= TapGap)
            {
                h.Second = true;
                h.SecondAt = now;
                h.LastTap = -10f;
            }
            else h.LastTap = now;
        }
        if (h.Second)
        {
            if (down) return true;
            h.Second = false;
            // A quick second tap lets it carry on sliding until it stops.
            if (now - h.SecondAt < TapLength) h.Free = true;
        }
        if (!h.Free) return false;
        if (!holding || stalled)
        {
            h.Free = false;
            return false;
        }
        return true;
    }

    private static bool Pressed(int hand)
    {
        if (_press == null && !_pressMissing)
        {
            _press = SteamVR_Input.GetBooleanActionFromPath(PressPath);
            _pressMissing = _press == null;
            if (_pressMissing) GrippyMod.Log.Warning($"No SteamVR action {PressPath}: the Press input can't work here.");
        }
        return _press != null && _press[hand == 0 ? SteamVR_Input_Sources.LeftHand : SteamVR_Input_Sources.RightHand].state;
    }

    // Postfix on SteamVRInputController.PopulateInput: the game's double-tap toggle grab is held back while a hand
    // holds something, when the taps were Grippy's.
    private static void Populated(SteamVRInputController __instance, ControllerInput input)
    {
        if (!Settings.Enabled.Value || input == null || !input.ToggleGrab.State) return;
        var source = Source(__instance);
        int hand = source == SteamVR_Input_Sources.LeftHand ? 0 : source == SteamVR_Input_Sources.RightHand ? 1 : -1;
        if (hand < 0 || !Holding(hand)) return;
        var h = Hands[hand];
        float now = Time.unscaledTime;
        bool ours = Settings.Input.Value switch
        {
            SlideInput.DoubleTap => now - h.TriggerAt <= GameTapWindow,
            SlideInput.Press => now - h.MovedAt <= GameTapWindow || Slider.IsSliding(hand),
            _ => false,
        };
        if (!ours) return;
        input.ToggleGrab.State = false;
        // The game folds the toggle into the release; put back only the real release button.
        var release = ReleaseToggle(__instance);
        input.ReleaseToggleGrab.State = release != null && release[source].state;
    }

    private static bool Holding(int hand)
    {
        var pc = PlayerController.Current;
        var c = pc == null ? null : hand == 0 ? pc.LeftController : pc.RightController;
        return c != null && c.Interactor != null && c.Interactor.IsInteracting;
    }

    // For the tablet: what each hand's slide input reads now.
    public static string Describe()
    {
        var pc = PlayerController.Current;
        if (pc == null) return "no player";
        return $"left {One(0, pc.LeftController)}, right {One(1, pc.RightController)}";
    }

    private static string One(int hand, Controller c)
    {
        var input = c != null && c.PlayerInput != null ? c.PlayerInput.RawInput : null;
        if (input == null) return "none";
        return Settings.Input.Value switch
        {
            SlideInput.Loosen => $"grip {input.GrabAxis:F2}",
            SlideInput.DoubleTap => input.GrabAssist.State ? "trigger down" : "trigger up",
            _ => Pressed(hand) ? "pressed" : "not pressed",
        };
    }
}
