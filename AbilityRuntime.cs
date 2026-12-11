#nullable enable
using System;
using System.Collections.Generic;

namespace AbilityKit;

/// <summary>
/// Slot-based ability state: what is equipped, what is cooling down, what is charging, and
/// what is streaming.
/// </summary>
/// <remarks>
/// Pure and node-free. It owns timing and gating; it never fires an effect, spawns anything,
/// or knows what an ability does. Drive it from your frame loop, read the results, and run
/// your own effects when it says a cast landed.
/// <para>
/// Slots are ints, matching how ability bars are actually built — one per key. The source
/// system called them tiers and used them the same way.
/// </para>
/// </remarks>
public sealed class AbilityRuntime
{
    private sealed class SlotState
    {
        public AbilityDef? Def;
        public float Cooldown;
        public bool Charging;
        public bool Streaming;
        public float Elapsed;
    }

    private readonly Dictionary<int, SlotState> _slots = new();

    private static int _announced;

    /// <summary>Creates an empty runtime. The first one in a process prints the liveness marker.</summary>
    public AbilityRuntime()
    {
        // Plain stdout, not GD.Print: the kit has no Godot dependency.
        if (System.Threading.Interlocked.Exchange(ref _announced, 1) == 0)
            Console.WriteLine("[AbilityKit] live");
    }

    private SlotState StateFor(int slot)
    {
        if (!_slots.TryGetValue(slot, out var state))
            _slots[slot] = state = new SlotState();
        return state;
    }

    /// <summary>
    /// Puts an ability in a slot, or clears it with null.
    /// </summary>
    /// <remarks>
    /// <b>The cooldown persists through a swap.</b> Otherwise swapping is a free cooldown
    /// reset, and the optimal play becomes swapping after every cast — which is not a
    /// decision, just an obligation.
    /// </remarks>
    public void Equip(int slot, AbilityDef? def)
    {
        var state = StateFor(slot);
        state.Def = def;
        state.Charging = false;
        state.Streaming = false;
        state.Elapsed = 0f;
    }

    public AbilityDef? Equipped(int slot) => _slots.TryGetValue(slot, out var s) ? s.Def : null;

    public float CooldownRemaining(int slot) => _slots.TryGetValue(slot, out var s) ? s.Cooldown : 0f;

    public bool IsCharging(int slot) => _slots.TryGetValue(slot, out var s) && s.Charging;

    public bool IsStreaming(int slot) => _slots.TryGetValue(slot, out var s) && s.Streaming;

    /// <summary>Charge progress from 0 to 1, or 0 when not charging.</summary>
    public float ChargeProgress(int slot)
    {
        if (!_slots.TryGetValue(slot, out var s) || !s.Charging) return 0f;
        if (s.Def is not { } def || def.ChargeSeconds <= 0f) return 1f;
        return Math.Clamp(s.Elapsed / def.ChargeSeconds, 0f, 1f);
    }

    /// <summary>How long the current stream has been running, or 0.</summary>
    public float StreamElapsed(int slot) =>
        _slots.TryGetValue(slot, out var s) && s.Streaming ? s.Elapsed : 0f;

    /// <summary>
    /// Whether a cast could start right now. Does not change anything — use it to grey out a
    /// hotbar icon.
    /// </summary>
    public CastRejection CanCast(int slot, float availableResource)
    {
        if (!_slots.TryGetValue(slot, out var state) || state.Def is not { } def)
            return CastRejection.EmptySlot;
        if (state.Charging || state.Streaming) return CastRejection.AlreadyCasting;
        if (state.Cooldown > 0f) return CastRejection.OnCooldown;
        if (availableResource < def.GateResource) return CastRejection.InsufficientResource;
        return CastRejection.Accepted;
    }

    /// <summary>
    /// Begins a cast.
    /// </summary>
    /// <param name="resourceSpent">
    /// What to deduct now. A charge-up ability pays on completion rather than on press, so
    /// this is 0 until the charge lands; continuous abilities pay by drain. Nothing is
    /// deducted for you — this module does not own your resource pool.
    /// </param>
    /// <returns>
    /// <see cref="CastRejection.Accepted"/> when the cast started. An instant ability is
    /// <b>already complete</b> at that point and its cooldown has begun; a charging or
    /// continuous one is now in progress and will report through <see cref="Tick"/>.
    /// </returns>
    public CastRejection TryCast(int slot, float availableResource, out float resourceSpent)
    {
        resourceSpent = 0f;

        var verdict = CanCast(slot, availableResource);
        if (verdict != CastRejection.Accepted) return verdict;

        var state = _slots[slot];
        var def = state.Def!.Value;
        state.Elapsed = 0f;

        if (def.IsContinuous)
        {
            state.Streaming = true;
            return CastRejection.Accepted;
        }

        if (def.RequiresCharge)
        {
            state.Charging = true;
            return CastRejection.Accepted;
        }

        resourceSpent = def.ResourceCost;
        state.Cooldown = def.CooldownSeconds;
        return CastRejection.Accepted;
    }

    /// <summary>
    /// Advances cooldowns, charges and streams.
    /// </summary>
    /// <param name="delta">Seconds since the last tick.</param>
    /// <param name="resourceAvailable">
    /// Current resource, used to cut a stream short when the caster runs dry. Ignored when
    /// nothing is streaming.
    /// </param>
    /// <param name="finished">Slots whose cooldown reached zero this tick.</param>
    /// <param name="ended">Charges and streams that ended this tick, and why.</param>
    /// <returns>
    /// Resource drained by continuous abilities this tick. Deduct it from your pool.
    /// </returns>
    public float Tick(
        double delta, float resourceAvailable,
        out IReadOnlyList<CooldownFinished> finished,
        out IReadOnlyList<CastEnded> ended)
    {
        List<CooldownFinished>? finishedList = null;
        List<CastEnded>? endedList = null;
        var drained = 0f;

        foreach (var pair in _slots)
        {
            var state = pair.Value;

            if (state.Cooldown > 0f)
            {
                state.Cooldown -= (float)delta;
                if (state.Cooldown <= 0f)
                {
                    state.Cooldown = 0f;
                    (finishedList ??= new List<CooldownFinished>()).Add(new CooldownFinished(pair.Key));
                }
            }

            if (state.Def is not { } def) continue;

            if (state.Charging)
            {
                state.Elapsed += (float)delta;
                if (state.Elapsed >= def.ChargeSeconds)
                {
                    var elapsed = state.Elapsed;
                    state.Charging = false;
                    state.Elapsed = 0f;
                    state.Cooldown = def.CooldownSeconds;
                    (endedList ??= new List<CastEnded>())
                        .Add(new CastEnded(pair.Key, CastEndReason.Completed, elapsed));
                }
            }
            else if (state.Streaming)
            {
                state.Elapsed += (float)delta;
                drained += def.DrainPerSecond * (float)delta;

                if (resourceAvailable - drained <= 0f)
                {
                    var elapsed = state.Elapsed;
                    EndStreamInternal(pair.Key, state, def);
                    (endedList ??= new List<CastEnded>())
                        .Add(new CastEnded(pair.Key, CastEndReason.ResourceExhausted, elapsed));
                }
            }
        }

        finished = (IReadOnlyList<CooldownFinished>?)finishedList ?? Array.Empty<CooldownFinished>();
        ended = (IReadOnlyList<CastEnded>?)endedList ?? Array.Empty<CastEnded>();
        return drained;
    }

    /// <summary>
    /// Ends a stream the caster released. Sets the cooldown and reports how long it ran.
    /// </summary>
    /// <remarks>
    /// A continuous ability's cooldown is <c>CooldownSeconds + how long it actually ran</c>.
    /// A flat cooldown would make tapping it strictly better than holding it, which
    /// contradicts the whole point of a held ability.
    /// </remarks>
    public CastEnded? ReleaseStream(int slot)
    {
        if (!_slots.TryGetValue(slot, out var state) || !state.Streaming) return null;
        if (state.Def is not { } def) return null;

        var elapsed = state.Elapsed;
        EndStreamInternal(slot, state, def);
        return new CastEnded(slot, CastEndReason.Released, elapsed);
    }

    private static void EndStreamInternal(int slot, SlotState state, AbilityDef def)
    {
        state.Streaming = false;
        state.Cooldown = def.CooldownSeconds + state.Elapsed;
        state.Elapsed = 0f;
    }

    /// <summary>
    /// Cancels a charge in progress. Returns what ended, or null if nothing was charging.
    /// </summary>
    /// <param name="fromDamage">
    /// When true, only abilities marked <see cref="AbilityDef.InterruptibleByDamage"/> are
    /// cancelled — the others shrug it off.
    /// </param>
    /// <remarks>
    /// A cancelled charge starts <b>no cooldown</b> and spends nothing. Punishing an
    /// interrupted cast twice — losing the effect and the cooldown — makes interruptible
    /// abilities unusable rather than risky.
    /// </remarks>
    public CastEnded? CancelCharge(int slot, bool fromDamage = false)
    {
        if (!_slots.TryGetValue(slot, out var state) || !state.Charging) return null;
        if (state.Def is not { } def) return null;
        if (fromDamage && !def.InterruptibleByDamage) return null;

        var elapsed = state.Elapsed;
        state.Charging = false;
        state.Elapsed = 0f;
        return new CastEnded(slot, fromDamage ? CastEndReason.Interrupted : CastEndReason.Released, elapsed);
    }

    /// <summary>Cancels every charge that damage can interrupt. Returns what ended.</summary>
    public IReadOnlyList<CastEnded> InterruptAll()
    {
        List<CastEnded>? ended = null;
        foreach (var pair in _slots)
        {
            if (!pair.Value.Charging) continue;
            var result = CancelCharge(pair.Key, fromDamage: true);
            if (result is { } cast) (ended ??= new List<CastEnded>()).Add(cast);
        }
        return (IReadOnlyList<CastEnded>?)ended ?? Array.Empty<CastEnded>();
    }

    /// <summary>Clears every cooldown, leaving equipment and casts alone.</summary>
    public void ResetCooldowns()
    {
        foreach (var state in _slots.Values) state.Cooldown = 0f;
    }

    /// <summary>Forgets every slot entirely.</summary>
    public void Clear() => _slots.Clear();
}
