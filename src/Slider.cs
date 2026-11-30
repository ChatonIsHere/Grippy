using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Grippy;

// The slide: shifts the hand joint's anchor along the item's grab line while the hand model follows the controller.
// Every so often, and at the end, it re-grabs at the new spot locally and sends a drop and grab so others see it.
internal static class Slider
{
    // Reported at most this often while sliding, when it has moved at least SyncStep of the line.
    private const float SyncEvery = 0.3f, SyncStep = 0.02f;
    // With another hand on it, how fast this hand runs along the handle to the controller, m/s.
    private const float RailSpeed = 3f;
    // Stopped this long after moving: stalled (a free double-tap slide ends).
    private const float StallTime = 0.2f;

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
        public Vector3 LastPos, LastVel, Acc;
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
        if (!Inputs.Wants(i, c, holding, s != null && s.Stalled))
        {
            End(i, commit: true);
            return;
        }
        if (s == null && (s = Slides[i] = Begin(c, it, held)) == null) return;
        Move(i, s, Time.deltaTime);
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
        var joint = JointOf(p, it);
        if (joint == null || joint.connectedBody == null) return null;
        float t = ParamT(gp);
        var s = new Slide
        {
            Hand = c, Interactor = it, Pickup = p, Linear = linear, Joint = joint, Anchor0 = joint.connectedAnchor,
            T0 = t, T = t, SyncedT = t, SyncedAt = Time.unscaledTime,
        };
        // The hand model follows the controller while the item slides through it.
        c.Hand?.Detach();
        if (Settings.Debug.Value) GrippyMod.Log.Msg($"Sliding {p.name} in the {(c == PlayerController.Current.LeftController ? "left" : "right")} hand from {t:F2}.");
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
        if (s.Pickup.Interactors.Count > 1)
        {
            // Another hand holds it still: this hand runs along the handle to where the controller is.
            var grip = s.Joint.connectedBody.transform.TransformPoint(s.Joint.connectedAnchor);
            float along = Mathf.Clamp(Vector3.Dot(handPos - grip, dir), -RailSpeed * dt, RailSpeed * dt);
            s.T = Mathf.Clamp01(s.T + along / length);
            s.Speed = 0f;
            s.HasLast = false;
        }
        else
        {
            // Alone in this hand: it slides under gravity (and the hand's own acceleration), against friction.
            if (s.HasLast)
            {
                var vel = (handPos - s.LastPos) / dt;
                s.Acc = Vector3.Lerp(s.Acc, Vector3.ClampMagnitude((vel - s.LastVel) / dt, 60f), 0.3f);
                s.LastVel = vel;
            }
            s.LastPos = handPos;
            s.HasLast = true;
            // The item moving down the line is the grip moving up it: T falls as the item falls.
            float drive = -Vector3.Dot(Physics.gravity * Settings.Gravity.Value - s.Acc, dir);
            float friction = Mathf.Max(0f, Settings.Friction.Value);
            if (Mathf.Abs(s.Speed) < 0.001f && Mathf.Abs(drive) <= friction) s.Speed = 0f;
            else
            {
                bool moving = Mathf.Abs(s.Speed) >= 0.001f;
                float sign = moving ? Mathf.Sign(s.Speed) : Mathf.Sign(drive);
                float next = s.Speed + (drive - sign * friction) * dt;
                // Friction stops it; it doesn't push it back.
                if (moving && Mathf.Sign(next) != sign) next = 0f;
                s.Speed = next;
            }
            s.T += s.Speed * dt / length;
            if (s.T <= 0f || s.T >= 1f)
            {
                s.T = Mathf.Clamp01(s.T);
                s.Speed = 0f;
            }
        }
        if (Mathf.Abs(s.T - before) > 0.00001f)
        {
            s.Moved = true;
            s.StillFor = 0f;
            Inputs.Moved(i);
        }
        else s.StillFor += dt;
        s.Stalled = s.Moved && s.StillFor >= StallTime;
        // The joint now holds the item by the new spot on the line.
        var shift = tr.TransformVector(perT * (s.T - s.T0));
        s.Joint.connectedAnchor = s.Anchor0 + s.Joint.connectedBody.transform.InverseTransformVector(shift);
        if (Mathf.Abs(s.T - s.SyncedT) >= SyncStep && Time.unscaledTime - s.SyncedAt >= SyncEvery) Commit(i, s, sliding: true);
    }

    // The slide stops: the grip is made real where it ended (and the hand model holds it again).
    private static void End(int i, bool commit)
    {
        var s = Slides[i];
        Slides[i] = null;
        if (s == null || !commit || s.Interactor == null || s.Pickup == null || s.Interactor.InteractingWith != s.Pickup) return;
        Commit(i, s, sliding: false);
        if (Settings.Debug.Value) GrippyMod.Log.Msg($"Slide ended at {s.T:F2}.");
    }

    private static void Commit(int i, Slide s, bool sliding)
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
        var joint = JointOf(s.Pickup, s.Interactor);
        if (joint == null || joint.connectedBody == null)
        {
            Slides[i] = null;
            return;
        }
        s.Joint = joint;
        s.Anchor0 = joint.connectedAnchor;
        s.T0 = s.SyncedT = s.T;
        s.SyncedAt = Time.unscaledTime;
        if (sliding) s.Hand.Hand?.Detach();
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

    private static Joint JointOf(Pickup p, Interactor it)
    {
        var joints = p.JointManager?.Joints;
        if (joints == null || !joints.TryGetValue(it, out var comp) || comp == null) return null;
        return comp is VelocityJoint v ? v.Joint : comp as Joint;
    }
}
