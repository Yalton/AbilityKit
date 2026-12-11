# AbilityKit (Godot C# addon)

Slot-based ability state for Godot 4 / C#: cooldowns, cast gating, charge-up with
interruption, and held continuous abilities whose cooldown scales with how long
you held them.

Dependency-free, and Godot-free in fact — nothing here has `using Godot`.

## Files

| File | Role |
|------|------|
| `AbilityTypes.cs` | `AbilityDef`, `CastRejection`, `CastEndReason`, `CooldownFinished`, `CastEnded`. |
| `AbilityRuntime.cs` | `AbilityRuntime` — slots, cooldowns, charges and streams. |

No `Log.cs`: the only output is the one-time liveness marker.

## Scope

This owns **timing and gating**. It never fires an effect, spawns a projectile,
plays an animation, or knows what an ability does. Drive it from your frame loop
and run your own effects when it tells you a cast landed.

That is the split that makes the framework portable: the source system's 3,436
lines were mostly sixteen concrete abilities and their VFX. What was reusable was
the ~250 lines deciding *when* they were allowed to happen.

## Install

```bash
git submodule add git@repo.billbert.co:artifactory/AbilityKit.git addons/AbilityKit
```

Submodule only: do not copy or edit the kit's files. If you already committed the
folder inline, `git rm -r --cached addons/AbilityKit` first; `git submodule add`
refuses a path that is already in the index.

## Wiring

No autoload and no setup step. Create one `AbilityRuntime` per caster and drive it
from that caster's frame loop:

```csharp
using Godot;
using AbilityKit;

public partial class Caster : Node
{
    private readonly AbilityRuntime _abilities = new();   // first one prints "[AbilityKit] live"
    private float _mana = 100f;

    public override void _Ready()
    {
        _abilities.Equip(0, new AbilityDef("bolt", ResourceCost: 25f, CooldownSeconds: 5f));
    }

    public override void _Process(double delta)
    {
        if (Input.IsActionJustPressed("ui_accept")
            && _abilities.TryCast(0, _mana, out var spend) == CastRejection.Accepted)
        {
            _mana -= spend;
            GD.Print("bolt!");
        }
        _mana -= _abilities.Tick(delta, _mana, out _, out _);
    }
}
```

Running the game prints `[AbilityKit] live` once, when the first `AbilityRuntime`
is created. The kit has no Godot dependency, so it writes the marker with
`Console.WriteLine`, which lands on the same stdout as `GD.Print`.

## API

```csharp
using AbilityKit;

private readonly AbilityRuntime _abilities = new();

// Setup.
_abilities.Equip(slot: 0, new AbilityDef("bolt", ResourceCost: 25f, CooldownSeconds: 5f));
_abilities.Equip(1, new AbilityDef("nova", ResourceCost: 40f, CooldownSeconds: 8f,
                                   ChargeSeconds: 1.5f, InterruptibleByDamage: true));
_abilities.Equip(2, new AbilityDef("beam", CooldownSeconds: 10f, IsContinuous: true,
                                   DrainPerSecond: 10f, MinStartResource: 15f));

// On button press.
if (_abilities.TryCast(slot, Resonance.Current, out var spend) == CastRejection.Accepted)
{
    Resonance.Current -= spend;                 // 0 for charge-ups and streams
    if (!_abilities.IsCharging(slot) && !_abilities.IsStreaming(slot))
        FireEffect(slot);                       // instant abilities are already done
}

// On button release, for a held ability.
if (_abilities.ReleaseStream(slot) is { } released) StopBeamVfx(released.Slot);

// Per frame.
var drained = _abilities.Tick(delta, Resonance.Current, out var finished, out var ended);
Resonance.Current -= drained;

foreach (var slot in finished) EmitSignal(SignalName.AbilityReady, slot.Slot);
foreach (var cast in ended)
{
    if (cast.Reason == CastEndReason.Completed) FireEffect(cast.Slot);   // the charge landed
    else StopChannelVfx(cast.Slot);
}

// On taking damage.
foreach (var cast in _abilities.InterruptAll()) StopChannelVfx(cast.Slot);
```

For a hotbar, `CanCast` changes nothing and tells you exactly why an icon should
be greyed: `OnCooldown`, `InsufficientResource`, `AlreadyCasting`, `EmptySlot`.

## Design notes

**Cooldown starts when a cast completes, not when it begins.** A charge-up that
started its cooldown on press would be cheaper to interrupt than to finish.

**An interrupted charge starts no cooldown and spends nothing.** Punishing an
interrupted cast twice — losing the effect *and* the cooldown — makes
interruptible abilities unusable rather than risky.

**Cooldown persists through a swap.** Otherwise swapping is a free cooldown reset
and the optimal play becomes swapping after every cast, which is not a decision,
just an obligation.

**A continuous ability's cooldown is base + how long it ran.** Hold a 10-second
beam for 5 seconds and wait 15. A flat cooldown would make tapping strictly better
than holding, which contradicts the point of a held ability.

**Continuous abilities gate on `MinStartResource`, not on a full cost.** They pay
by drain, so the number that gates them is different from the number a one-shot
pays. `AbilityDef.GateResource` returns whichever applies, so a cost bar can fill
toward the value that actually blocks the cast.

**Nothing is deducted for you.** `TryCast` reports what to spend and `Tick`
returns what streams drained; the module does not own your resource pool, so it
cannot get out of sync with it.

**`Tick` allocates nothing when nothing happens** — no cooldown finished, no cast
ended — which is almost every frame.

## Porting caveats

Coupling-cut of `Astracide/Subsystems/AbilitySystem/` (3,436 lines, 19 files).

- **All sixteen concrete abilities were left behind** — frost nova, gravity well,
  decoy, siphon, shift, heal, ignite, beam and the rest. Those are Astracide's
  content. This module is the framework they ran on.
- **`BaseAbility : Node3D` was left behind.** Beyond the lifecycle it names
  `Player`, `WeaponManager`, `GameManager`, `ItemRegistry`, `AbilityRegistryEntry`,
  `PhysicsDeferredQueue`, `LeftArmAnimationType`, `GameConstants`, `PackedScene`
  VFX fields, rune colours and voice lines. Its `LoadFromRegistry` copies fourteen
  fields off a registry resource — that is `AbilityDef`'s job now, authored
  however you like.
- **`AbilityManager : Node` → `AbilityRuntime`.** The cooldown dictionary keyed by
  tier, the cast gate, the charge tick and the continuous-stream lifecycle all
  survive. Its spawn-point resolution, animation dispatch, registry instancing and
  three `[Signal]`s do not.
- **"Tier" → "slot".** The source used the word tier for what is an ability-bar
  index, and both meanings appear in its code. Slots are ints here.
- **The signals became return values.** `AbilityUsed`, `AbilityCooldownUpdate` and
  `AbilityChargeProgress` are a non-`Node`'s problem; `Tick` reports what finished
  and what ended, and `ChargeProgress(slot)` is a poll.
- **`OnCastInitiated` / `OnCastCanceled` were dropped.** Both existed to spawn and
  clean up hand-glyph VFX at the moment of the button press. `TryCast` returning
  `Accepted` is the same moment; do your VFX there.
- **Resource draining is reported, not applied.** The source read
  `resonanceComponent.CurrentResonance` directly and mutated it.
- **`AllowMovementDuringCharge` is carried but not enforced.** This module does not
  move anything. It is on `AbilityDef` so a caster reads one definition instead of
  keeping a parallel table.

## Provenance

Extracted from `Astracide/Subsystems/AbilitySystem/`. The catalog rated this B3
with `GameManager×51` as the real cost and recommended extracting the framework
rather than the content — reframing it from 3,436 lines to roughly 1,300. The
framework turned out smaller still: once VFX, animation, spawn points and registry
loading go, what is left is cooldowns, gating, charge and streams.

Pairs naturally with `StatKit` if ability costs or cooldowns should scale with
stats — compute the scaled value, then build the `AbilityDef` from it. Per the
library's flat rule there is no reference between the two.
