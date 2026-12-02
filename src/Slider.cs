using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Grippy;

// The slide: shifts the hand joint's anchor along the item's grab line. The hand isn't detached: the joint lives on its
// grip point, and detaching moves that back to rest, yanking the item.
// The game moves a held item by setting its velocity in the physics step (VelocityJoint.FixedUpdate), so the slide
// runs there too: moved by velocity, the item stays smooth between physics steps.
// Every so often while sliding the new spot is sent to the server; at the end the hand re-grabs there.
internal static class Slider
{
    // Reported at most this often while sliding, when it has moved at least SyncStep of the line.
    private const float SyncEvery = 0.3f, SyncStep = 0.02f;
    // With another hand on it, how fast this hand runs along the handle to the controller, m/s.
    private const float RailSpeed = 3f;
    // Stopped this long after moving: stalled (a free double-tap slide ends).
    private const float StallTime = 0.2f;
    // Further than this from the hand, metres, and the slide gives up.
    private const float MaxGap = 1f;
    // A catch point holds the grip this long, seconds; faster than Flick (m/s) goes straight through.
    private const float CatchTime = 0.25f, Flick = 2.5f;

    private sealed class Slide
    {
        public Controller Hand;
        public Interactor Interactor;
        public Pickup Pickup;
        public Vector3 Linear;
        public Joint Joint;
        public Vector3 Anchor0;
        public float T0, T, Speed, SyncedT, SyncedAt, StillFor;
        public bool Moved, Stalled, HasLast;
        public Vector3 LastPos, LastVel, Acc, TraceFrom;
        // Two-handed: how far along the line the controller was from the grip when this started (null: not yet).
        public float? RailFrom;
        public float TraceAt, Drive;
        // The reachable stretch of the line, the catch points on it, and a catch being held.
        public float Min, Max = 1f, CatchUntil, LastCatch = -1f;
        public List<float> Catches = new();
        public bool AtEnd;
        // The game's VelocityJoint holds it (slides in the physics step); and this step's slide, for its velocity.
        public bool ByVelocity;
        public Vector3 Push;
    }

    private static readonly Slide[] Slides = new Slide[2];
    // Grips to report on the next frame, so a mod's own message from GrippyApi.Regrabbing reaches the server first.
    private static readonly List<(Interactor hand, Pickup pickup)> Pending = new();

    private static readonly AccessTools.FieldRef<Pickup, Dictionary<Interactor, GrabPointParameters>> ToGrabPoint =
        AccessTools.FieldRefAccess<Pickup, Dictionary<Interactor, GrabPointParameters>>("interactorToGrabPoint");
    private static readonly AccessTools.FieldRef<Pickup, GrabPoint> BestGrab = AccessTools.FieldRefAccess<Pickup, GrabPoint>("bestGrab");
    private static readonly AccessTools.FieldRef<Pickup, Interactor> BestGrabInteractor =
        AccessTools.FieldRefAccess<Pickup, Interactor>("bestGrabInteractor");
    private static readonly AccessTools.FieldRef<Pickup, float> GrabScale = AccessTools.FieldRefAccess<Pickup, float>("grabPointsScale");
    private static readonly AccessTools.FieldRef<GrabPoint, Vector3> LinearOf = AccessTools.FieldRefAccess<GrabPoint, Vector3>("linear");
    private static readonly AccessTools.FieldRef<GrabPointParameters, float> ParamT =
        AccessTools.FieldRefAccess<GrabPointParameters, float>("lastLinearPosition");
    private static readonly MethodInfo SendStart = AccessTools.Method(typeof(Interactor), "SendNetworkInteract");
    private static readonly MethodInfo SendEnd = AccessTools.Method(typeof(Interactor), "SendNetworkInteractEnd");

    public static void Patch(HarmonyLib.Harmony harmony)
    {
        var step = AccessTools.Method(typeof(VelocityJoint), "FixedUpdate");
        harmony.Patch(step, prefix: new HarmonyMethod(typeof(Slider), nameof(BeforeStep)), postfix: new HarmonyMethod(typeof(Slider), nameof(AfterStep)));
    }

    public static bool IsSliding(int hand) => Slides[hand] != null;

    public static bool IsSliding(Interactor hand) =>
        hand != null && ((Slides[0] != null && Slides[0].Interactor == hand) || (Slides[1] != null && Slides[1].Interactor == hand));

    public static void Tick()
    {
        Report();
        var pc = PlayerController.Current;
        if (pc == null || ApplicationManager.IsHeadless)
        {
            Clear();
            return;
        }
        if (!Settings.Enabled.Value)
        {
            End(0, commit: true);
            End(1, commit: true);
            return;
        }
        Step(0, pc.LeftController);
        Step(1, pc.RightController);
    }

    public static void Clear()
    {
        Slides[0] = Slides[1] = null;
        Pending.Clear();
    }

    private static void Step(int i, Controller c)
    {
        var it = c != null ? c.Interactor : null;
        var held = it != null && it.IsInteracting ? it.InteractingWith as Pickup : null;
        bool holding = held != null && !held.IsDocked;
        var s = Slides[i];
        if (s != null && (s.Interactor != it || s.Pickup != held || !holding))
        {
            // Dropped or swapped: the game's release has already put things right.
            Slides[i] = null;
            s = null;
        }
        if (s != null && Vector3.Distance(it.InteractionPoint.position, s.Joint.connectedBody.transform.TransformPoint(s.Joint.connectedAnchor)) > MaxGap)
        {
            // The item is far from the hand (a teleport, or the server moved it): end without a re-grab or report.
            if (Settings.Debug.Value) GrippyMod.Log.Msg($"Slide dropped: {held.name} is too far from the hand.");
            Slides[i] = null;
            return;
        }
        if (!Inputs.Wants(i, c, holding, s != null && s.Stalled))
        {
            End(i, commit: true);
            return;
        }
        if (s == null && (s = Slides[i] = Begin(c, it, held)) == null) return;
        Track(s, Time.deltaTime);
        if (!s.ByVelocity) Move(i, s, Time.deltaTime);
    }

    // Before the game's velocity joint steps: slide this hand's grip, so the joint pulls on the new spot.
    private static void BeforeStep(VelocityJoint __instance)
    {
        if (Slides[0] == null && Slides[1] == null) return;
        try
        {
            for (int i = 0; i < 2; i++)
                if (Slides[i] is { } s && s.Joint == __instance.Joint) Move(i, s, Time.fixedDeltaTime);
        }
        catch (System.Exception e)
        {
            GrippyMod.Log.Error($"slide step: {e}");
            Clear();
        }
    }

    // After it has set the item's velocity: add the slide, so the item moves through the hand in this step.
    private static void AfterStep(VelocityJoint __instance)
    {
        for (int i = 0; i < 2; i++)
        {
            if (Slides[i] is not { } s || s.Joint != __instance.Joint || s.Push == Vector3.zero) continue;
            if (s.Joint.connectedBody != null) s.Joint.connectedBody.velocity += s.Push;
            s.Push = Vector3.zero;
        }
    }

    // The controller's acceleration, each frame (the grip point jumps when the game re-grabs, so not from that).
    private static void Track(Slide s, float dt)
    {
        if (dt <= 0f) return;
        var ctl = s.Hand.transform.position;
        if (s.HasLast)
        {
            var vel = (ctl - s.LastPos) / dt;
            s.Acc = Vector3.Lerp(s.Acc, Vector3.ClampMagnitude((vel - s.LastVel) / dt, 60f), 0.3f);
            s.LastVel = vel;
        }
        s.LastPos = ctl;
        s.HasLast = true;
    }

    private static Slide Begin(Controller c, Interactor it, Pickup p)
    {
        var map = ToGrabPoint(p);
        if (map == null || !map.TryGetValue(it, out var gp) || gp == null) return null;
        var point = gp.GrabPointForPickup(p);
        if (point == null) return null;
        var linear = LinearOf(point);
        // A grab point, not a line: nothing to slide along.
        if (linear.sqrMagnitude <= 0.001f) return null;
        var joint = JointOf(p, it, out bool byVelocity);
        if (joint == null || joint.connectedBody == null) return null;
        float t = ParamT(gp);
        var s = new Slide
        {
            Hand = c, Interactor = it, Pickup = p, Linear = linear, Joint = joint, Anchor0 = joint.connectedAnchor,
            T0 = t, T = t, SyncedT = t, SyncedAt = Time.unscaledTime, TraceFrom = p.transform.position, ByVelocity = byVelocity,
        };
        // Where the hand can go (not into the head or guard) and where it catches (the item's other grab points).
        float lossy = Mathf.Approximately(p.transform.lossyScale.y, 0f) ? 1f : p.transform.lossyScale.y, scale = GrabScale(p);
        var perT = linear * scale / lossy;
        float length = p.transform.TransformVector(perT).magnitude;
        if (length >= 0.01f)
        {
            var start = Stops.Start(point, p.transform, scale, lossy);
            (s.Min, s.Max) = Stops.Free(p, start, perT, t, length);
            s.Catches = Stops.Catches(p, point, start, perT, s.Min, s.Max, length, scale, lossy);
        }
        if (Settings.Debug.Value)
            GrippyMod.Log.Msg($"Sliding {p.name} in the {(c == PlayerController.Current.LeftController ? "left" : "right")} hand from {t:F2}, "
                + $"free {s.Min:F2} to {s.Max:F2}, catches at {string.Join(", ", s.Catches.Select(x => x.ToString("F2")))}.");
        return s;
    }

    private static void Move(int i, Slide s, float dt)
    {
        if (dt <= 0f) return;
        var tr = s.Pickup.transform;
        float lossy = tr.lossyScale.y;
        if (Mathf.Approximately(lossy, 0f)) lossy = 1f;
        // The line in the item's own space, per unit of T (as GrabPoint.ApplyTo places it), and in the world.
        var perT = s.Linear * GrabScale(s.Pickup) / lossy;
        var axis = tr.TransformVector(perT);
        float length = axis.magnitude;
        if (length < 0.01f) return;
        var dir = axis / length;
        var handPos = s.Interactor.InteractionPoint.position;
        float before = s.T;
        bool follow = s.Pickup.Interactors.Count > 1 || Settings.Mode.Value == SlideMode.Hand;
        if (follow)
        {
            // The hand runs along the handle after its controller, and the item stays where it is along it. (The
            // grip point is on the joint, so it would only catch up at each re-grab.)
            var grip = s.Joint.connectedBody.transform.TransformPoint(s.Joint.connectedAnchor);
            float off = Vector3.Dot(s.Hand.transform.position - grip, dir);
            s.RailFrom ??= off;
            float along = Mathf.Clamp(off - s.RailFrom.Value, -RailSpeed * dt, RailSpeed * dt);
            s.T = Mathf.Clamp(s.T + along / length, s.Min, s.Max);
            s.Speed = 0f;
            // A tick passing a catch point.
            foreach (var stop in s.Catches)
                if ((stop - before) * (stop - s.T) < 0f) Haptics.Tick(i);
        }
        else
        {
            // Alone in this hand: it slides under gravity (and the hand's own acceleration), against friction.
            // The item moving down the line is the grip moving up it: T falls as the item falls.
            float drive = s.Drive = -Vector3.Dot(Physics.gravity * Settings.Gravity.Value - s.Acc, dir);
            float friction = Mathf.Max(0f, Settings.Friction.Value);
            if (Time.unscaledTime < s.CatchUntil) s.Speed = 0f;
            else if (Mathf.Abs(s.Speed) < 0.001f && Mathf.Abs(drive) <= friction) s.Speed = 0f;
            else
            {
                bool moving = Mathf.Abs(s.Speed) >= 0.001f;
                float sign = moving ? Mathf.Sign(s.Speed) : Mathf.Sign(drive);
                float next = s.Speed + (drive - sign * friction) * dt;
                // Friction stops it; it doesn't push it back.
                if (moving && Mathf.Sign(next) != sign) next = 0f;
                s.Speed = next;
            }
            float to = s.T + s.Speed * dt / length;
            // Passing a catch point at a normal speed holds the grip there a moment; a flick goes through.
            if (Mathf.Abs(s.Speed) < Flick)
                foreach (var stop in s.Catches)
                {
                    if (stop == s.LastCatch || (stop - s.T) * (stop - to) > 0f) continue;
                    to = stop;
                    s.Speed = 0f;
                    s.CatchUntil = Time.unscaledTime + CatchTime;
                    s.LastCatch = stop;
                    Haptics.Tick(i);
                    break;
                }
            s.T = to;
            if (s.T <= s.Min || s.T >= s.Max)
            {
                s.T = Mathf.Clamp(s.T, s.Min, s.Max);
                s.Speed = 0f;
            }
            // Away from the last catch again: it can catch there next time.
            if (s.LastCatch >= 0f && Mathf.Abs(s.T - s.LastCatch) * length > 0.03f) s.LastCatch = -1f;
        }
        // A tick on reaching either end of the reachable stretch.
        bool atEnd = s.T <= s.Min + 0.0001f || s.T >= s.Max - 0.0001f;
        if (atEnd && !s.AtEnd && Mathf.Abs(s.T - before) > 0.00001f) Haptics.Tick(i);
        s.AtEnd = atEnd;
        if (Mathf.Abs(s.T - before) > 0.00001f)
        {
            s.Moved = true;
            s.StillFor = 0f;
            Inputs.Moved(i);
            Haptics.Rumble(i, (s.T - before) * length / dt);
        }
        else s.StillFor += dt;
        s.Stalled = s.Moved && s.StillFor >= StallTime;
        // The joint now holds the item by the new spot on the line. Sliding under gravity, the item moves by this
        // step itself, by velocity in this physics step, so the joint has nothing to pull on: the hand stays put
        // while the item slides through it. (Following the hand, the hand is the one that moves.)
        var shift = tr.TransformVector(perT * (s.T - s.T0));
        s.Joint.connectedAnchor = s.Anchor0 + s.Joint.connectedBody.transform.InverseTransformVector(shift);
        if (s.ByVelocity && !follow) s.Push = -tr.TransformVector(perT * (s.T - before)) / dt;
        if (Settings.Debug.Value && Time.unscaledTime >= s.TraceAt)
        {
            // Four times a second: where the item's held spot is against the hand, to see it jump.
            s.TraceAt = Time.unscaledTime + 0.25f;
            var held = s.Joint.connectedBody.transform.TransformPoint(s.Joint.connectedAnchor);
            GrippyMod.Log.Msg($"T {s.T:F3} speed {s.Speed:F2} drive {s.Drive:F2} acc {s.Acc.magnitude:F1} | hand-to-grip {Vector3.Distance(handPos, held):F3} m, "
                + $"item moved {Vector3.Distance(tr.position, s.TraceFrom):F3} m | joint on {s.Joint.gameObject.name}, connected {s.Joint.connectedBody.name}");
            s.TraceFrom = tr.position;
        }
        if (Mathf.Abs(s.T - s.SyncedT) >= SyncStep && Time.unscaledTime - s.SyncedAt >= SyncEvery) Sync(s);
    }

    // The slide stops: the grip is made real where it ended.
    private static void End(int i, bool commit)
    {
        var s = Slides[i];
        Slides[i] = null;
        if (s == null || !commit || s.Interactor == null || s.Pickup == null || s.Interactor.InteractingWith != s.Pickup) return;
        Commit(i, s);
        if (Settings.Debug.Value) GrippyMod.Log.Msg($"Slide ended at {s.T:F2}.");
    }

    // While sliding: tell the server where the grip is now. The joint here stays as it is; rebuilding it jumps.
    private static void Sync(Slide s)
    {
        var map = ToGrabPoint(s.Pickup);
        if (map == null || !map.TryGetValue(s.Interactor, out var gp) || gp == null) return;
        ParamT(gp) = s.T;
        gp.Applied(s.Pickup).LastLinearPosition = s.T;
        s.SyncedT = s.T;
        s.SyncedAt = Time.unscaledTime;
        GrippyApi.RaiseRegrabbing(s.Pickup, s.Interactor);
        Pending.Add((s.Interactor, s.Pickup));
    }

    private static void Commit(int i, Slide s)
    {
        var map = ToGrabPoint(s.Pickup);
        if (map == null || !map.TryGetValue(s.Interactor, out var gp) || gp == null) return;
        bool changed = Mathf.Abs(s.T - s.SyncedT) > 0.0005f;
        var point = gp.Applied(s.Pickup);
        point.LastLinearPosition = s.T;
        BestGrab(s.Pickup) = point;
        BestGrabInteractor(s.Pickup) = s.Interactor;
        // DestroyJoint takes the VelocityJoint but leaves its ConfigurableJoint until the item is let go: take it too.
        if (s.Pickup.JointManager.Joints.TryGetValue(s.Interactor, out var old) && old is VelocityJoint vj && vj.Joint != null)
            Object.DestroyImmediate(vj.Joint);
        s.Pickup.DestroyJoint(s.Interactor);
        s.Pickup.GrabWith(s.Interactor, isGrabbingFromDock: false);
        var joint = JointOf(s.Pickup, s.Interactor, out s.ByVelocity);
        if (joint == null || joint.connectedBody == null)
        {
            Slides[i] = null;
            return;
        }
        s.Joint = joint;
        s.Anchor0 = joint.connectedAnchor;
        s.T0 = s.SyncedT = s.T;
        s.SyncedAt = Time.unscaledTime;
        if (Settings.Debug.Value)
            GrippyMod.Log.Msg($"Re-grabbed {s.Pickup.name} at {s.T:F2}: speed {s.Speed:F2} m/s, hand acceleration {s.Acc.magnitude:F1} m/s².");
        if (!changed) return;
        GrippyApi.RaiseRegrabbing(s.Pickup, s.Interactor);
        Pending.Add((s.Interactor, s.Pickup));
    }

    // Last frame's grips, to the server: a drop and a grab of the same item by the same hand, at the new spot.
    private static void Report()
    {
        if (Pending.Count == 0) return;
        foreach (var (it, p) in Pending)
        {
            if (it == null || p == null || it.InteractingWith != p) continue;
            var map = ToGrabPoint(p);
            if (map == null || !map.TryGetValue(it, out var gp) || gp == null) continue;
            // The grab message carries the pickup's best grab: this hand's.
            BestGrab(p) = gp.Applied(p);
            BestGrabInteractor(p) = it;
            SendEnd.Invoke(it, new object[] { p, false });
            SendStart.Invoke(it, new object[] { p, false, it.IsToggleHolding });
            if (Settings.Debug.Value) GrippyMod.Log.Msg($"Reported the grip on {p.name} at {ParamT(gp):F2}.");
        }
        Pending.Clear();
    }

    private static Joint JointOf(Pickup p, Interactor it, out bool byVelocity)
    {
        byVelocity = false;
        var joints = p.JointManager?.Joints;
        if (joints == null || !joints.TryGetValue(it, out var comp) || comp == null) return null;
        byVelocity = comp is VelocityJoint;
        return comp is VelocityJoint v ? v.Joint : comp as Joint;
    }
}
