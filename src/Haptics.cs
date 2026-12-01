using UnityEngine;
using Valve.VR;

namespace Grippy;

// What a slide feels like in the hand, through the game's own vibration action: a light rumble while it moves (a
// little stronger the faster it goes), and a firmer tick when it stops at the end of its range or a catch point.
internal static class Haptics
{
    private const string Path = "/actions/a_township_tale/out/Haptic";
    // The rumble is sent in short bursts, one at most this often per hand, seconds.
    private const float Burst = 0.05f;

    private static SteamVR_Action_Vibration _action;
    private static bool _missing;
    private static readonly float[] Next = new float[2];

    public static void Rumble(int hand, float speed)
    {
        if (!Ready() || Time.unscaledTime < Next[hand]) return;
        Next[hand] = Time.unscaledTime + Burst;
        _action.Execute(0f, Burst * 1.2f, 90f, Mathf.Clamp(0.04f + 0.06f * Mathf.Abs(speed), 0.04f, 0.18f), Source(hand));
    }

    public static void Tick(int hand)
    {
        if (!Ready()) return;
        Next[hand] = Time.unscaledTime + Burst;
        _action.Execute(0f, 0.035f, 180f, 0.6f, Source(hand));
    }

    private static bool Ready()
    {
        if (!Settings.Haptics.Value) return false;
        if (_action == null && !_missing)
        {
            _action = SteamVR_Input.GetVibrationActionFromPath(Path);
            _missing = _action == null;
            if (_missing) GrippyMod.Log.Warning($"No SteamVR action {Path}: no haptics here.");
        }
        return _action != null;
    }

    private static SteamVR_Input_Sources Source(int hand) => hand == 0 ? SteamVR_Input_Sources.LeftHand : SteamVR_Input_Sources.RightHand;
}
