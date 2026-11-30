# Grippy

Sliding grip for A Township Tale. Hold a button and whatever you're holding slides through your hand along its handle,
so you can move your grip without letting go.

- **One hand on it:** point it down and it slides under gravity until you let go of the button, or it reaches the end
  of the handle. A flick of the hand moves it too.
- **Both hands on it:** the sliding hand runs along the handle to wherever you move it, while the other hand holds the
  item steady. Use it to reposition on a two-handed weapon.

Grippy is **client only**. Servers and other players don't need it. Your client moves the item in your hand, then tells
the server about the new grip with the game's own drop and grab messages, so everyone else sees your hand move to the
new spot. They see it in steps, about three times a second while you slide, rather than smoothly.

It only works on things whose grip is a line (handles, poles, shafts). Items you can only grab at one spot don't slide.

## Dependencies

| Dependency | Where | | What for |
| --- | --- | --- | --- |
| [MelonLoader](https://github.com/LavaGang/MelonLoader) 0.7 | client | required | loading the mod |
| [TabletUILib](https://github.com/SmoothieBrain/TabletUILib) | client | optional | the settings app on your tablet |

## Settings

Grippy is **off by default**. Turn it on from the Grippy app on your tablet (needs
TabletUILib), or in `UserData/MelonPreferences.cfg` under `[Grippy]`.

| Setting | Default | What it does |
|---|---|---|
| `Enabled` | `false` | Sliding grip on or off. |
| `Input` | `Press` | How you start a slide; see below. |
| `Friction` | `2.5` | How hard it is to slide, in m/s². At 2.5 a handle starts sliding at about 15° below level; 0 slides on any tilt. |
| `Gravity` | `1` | How strongly gravity pulls the item through your hand. |
| `LoosenBelow` | `0.6` | For `Loosen`: how far you relax your grip (0 to 1) before it slides. |
| `Debug` | `false` | Logs each slide. |

### Inputs

| Input | How | Notes |
|---|---|---|
| `Press` | Hold the game's toggle-grab button. On Index that's pressing the trackpad down. | On Touch controllers the toggle-grab button is the trigger. |
| `DoubleTap` | Double-tap the trigger while holding something. Hold the second press to slide, or make it a quick tap and the item slides on its own until it stops or you press the trigger again. | On Touch, double-tapping the trigger is also the game's toggle grab, so Grippy takes it over while you hold something. |
| `Loosen` | Relax your grip part-way while still holding. Squeeze again to stop. | The gap between "loose" and "dropped" is small on some controllers; adjust `LoosenBelow`. |

In `Press` and `DoubleTap`, a double press that was Grippy's doesn't also switch on the game's toggle grab.

## For mod authors

When Grippy reports a slid grip, the server sees the hand drop the item and grab it again straight away. If your mod
reacts to releases (throws, for example), listen for Grippy's event and ignore that drop:

```csharp
var regrabbing = AccessTools.TypeByName("Grippy.GrippyApi")?.GetEvent("Regrabbing");
regrabbing?.AddEventHandler(null, (Action<Pickup, Interactor>)OnRegrab);
```

The event fires on the client one frame before the drop and grab go out, so a message your mod sends from the handler
reaches the server first. Mjolnir does this. `GrippyApi.IsSliding(interactor)` says whether a hand is sliding now.

## Building

Set `GameDir` in `Local.props` to a client install with MelonLoader, put `TabletUILib-PC.dll` from its releases in
`lib/` as `TabletUILib.dll`, then `dotnet build -c Release`.

The build runs on GitHub Actions against [att-stubs](https://github.com/ChatonIsHere/att-stubs), and each push to main is released as `YY.M.N`.

Icon: <a href="https://www.flaticon.com/free-icons/fist" title="fist icons">Fist icons created by Magnific - Flaticon</a>
