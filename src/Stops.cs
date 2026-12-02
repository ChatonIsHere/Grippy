using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Grippy;

// Where a hand can go on a grab line and where it likes to stop. Positions on the line are T, 0 to 1, as the game
// keeps them; a point on it is the item's TransformPoint(start + perT * T), with start and perT in the item's space
// divided by its scale (as GrabPoint.ApplyTo places a grip).
internal static class Stops
{
    // A hand, roughly: a ball this wide round the line, metres (about half a hand across the fingers).
    private const float Hand = 0.025f;
    // The line is checked every this many metres.
    private const float Step = 0.01f;
    // Catch points closer than this to each other or to the ends are left out, metres.
    private const float Apart = 0.03f;
    // Another grab point counts only if it's this close to the line, metres.
    private const float Near = 0.05f;

    private static readonly Collider[] Found = new Collider[32];
    private static readonly AccessTools.FieldRef<GrabPoint, Vector3> PositionOf = AccessTools.FieldRefAccess<GrabPoint, Vector3>("position");
    private static readonly AccessTools.FieldRef<GrabPoint, Transform> TransformOf = AccessTools.FieldRefAccess<GrabPoint, Transform>("transform");
    private static readonly AccessTools.FieldRef<GrabPoint, bool> UsingLocal = AccessTools.FieldRefAccess<GrabPoint, bool>("isUsingLocal");
    private static readonly AccessTools.FieldRef<GrabPoint, Vector3> LinearOf = AccessTools.FieldRefAccess<GrabPoint, Vector3>("linear");

    // A grab point's start in the item's space, divided by the item's scale (as CheckScore and ApplyTo work it out).
    public static Vector3 Start(GrabPoint g, Transform item, float scale, float lossy)
    {
        var t = TransformOf(g);
        var p = t == null ? PositionOf(g) : UsingLocal(g) ? t.localPosition : item.InverseTransformPoint(t.position);
        return p * scale / lossy;
    }

    // The stretch of the line a hand can reach from t0: out each way until a hand there would touch another part of
    // the item (its head, guard or pommel). The parts under the hand at t0 are its own and never block.
    public static (float min, float max) Free(Pickup p, Vector3 start, Vector3 perT, float t0, float length)
    {
        var tr = p.transform;
        var root = p.CraftingPart?.GetTopLevel()?.Pickup?.transform ?? tr;
        var own = new HashSet<Component>(Hits(tr.TransformPoint(start + perT * t0), 0.01f, root).Select(PartOf));
        // Nothing found under the hand (a line off the collider's surface): no way to tell parts apart.
        if (own.Count == 0) return (0f, 1f);
        Collider by = null;
        bool Blocked(float t)
        {
            by = Hits(tr.TransformPoint(start + perT * t), Hand, root).FirstOrDefault(c => !own.Contains(PartOf(c)));
            return by != null;
        }
        float dt = Step / length, min = t0, max = t0;
        while (max + dt <= 1f && !Blocked(max + dt)) max += dt;
        if (max + dt > 1f && !Blocked(1f)) max = 1f;
        if (by != null && Settings.Debug.Value) GrippyMod.Log.Msg($"Stopped at {max:F2} by {by.name} on {PartOf(by).name}.");
        by = null;
        while (min - dt >= 0f && !Blocked(min - dt)) min -= dt;
        if (min - dt < 0f && !Blocked(0f)) min = 0f;
        if (by != null && Settings.Debug.Value) GrippyMod.Log.Msg($"Stopped at {min:F2} by {by.name} on {PartOf(by).name}.");
        return (min, max);
    }

    // Ideal hand positions on the line: the item's other grab points (both ends of a line), where they lie on it.
    public static List<float> Catches(Pickup p, GrabPoint current, Vector3 start, Vector3 perT, float min, float max, float length, float scale, float lossy)
    {
        var tr = p.transform;
        var list = new List<float>();
        float apart = Apart / length;
        foreach (var g in p.GrabPoints)
        {
            if (g == null || g == current || g.IsDisabled) continue;
            var at = Start(g, tr, scale, lossy);
            foreach (var point in new[] { at, at + LinearOf(g) * scale / lossy })
            {
                float t = Vector3.Dot(point - start, perT) / perT.sqrMagnitude;
                if (tr.TransformVector(start + perT * t - point).magnitude > Near) continue;
                if (t <= min + apart || t >= max - apart || list.Any(x => Mathf.Abs(x - t) < apart)) continue;
                list.Add(t);
            }
        }
        list.Sort();
        return list;
    }

    // The item's solid colliders touching a ball here.
    private static IEnumerable<Collider> Hits(Vector3 at, float radius, Transform root)
    {
        int n = Physics.OverlapSphereNonAlloc(at, radius, Found, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = Found[i];
            Found[i] = null;
            if (c != null && !c.isTrigger && c.transform.IsChildOf(root)) yield return c;
        }
    }

    // The part a collider belongs to: its nearest pickup (each crafted part has one), else the collider itself.
    private static Component PartOf(Collider c) => (Component)c.GetComponentInParent<Pickup>() ?? c;
}
