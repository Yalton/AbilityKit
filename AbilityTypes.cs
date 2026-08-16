#nullable enable
namespace AbilityKit;

/// <summary>
/// Static description of one ability. Pure data — share one instance across every caster that
/// has it.
/// </summary>
/// <param name="Id">Caller-defined ability id.</param>
/// <param name="ResourceCost">
/// Charged up front on a successful cast. Continuous abilities charge nothing up front — see
/// <paramref name="DrainPerSecond"/>.
/// </param>
/// <param name="CooldownSeconds">Cooldown started when the cast completes, not when it begins.</param>
/// <param name="ChargeSeconds">
/// Wind-up before the effect fires. Zero casts instantly.
/// </param>
/// <param name="InterruptibleByDamage">Whether taking damage cancels a charge in progress.</param>
/// <param name="AllowMovementDuringCharge">
/// Informational — this module does not move anything. Surfaced so the caster can read one
/// definition rather than keeping a parallel table.
/// </param>
/// <param name="IsContinuous">
/// A held stream rather than a one-shot: no up-front cost, drains while held, and its cooldown
/// is decided when the stream ends.
/// </param>
/// <param name="DrainPerSecond">Resource drained per second while a continuous ability runs.</param>
/// <param name="MinStartResource">
/// Minimum resource needed to *begin* a continuous ability. Distinct from
/// <paramref name="ResourceCost"/> so a cost bar can fill toward the number that actually
/// gates the cast.
/// </param>
public readonly record struct AbilityDef(
    string Id,
    float ResourceCost = 0f,
    float CooldownSeconds = 0f,
    float ChargeSeconds = 0f,
    bool InterruptibleByDamage = false,
    bool AllowMovementDuringCharge = true,
    bool IsContinuous = false,
    float DrainPerSecond = 0f,
    float MinStartResource = 0f)
{
    /// <summary>The resource threshold that actually gates starting this ability — what a
    /// cost bar should fill toward.</summary>
    public float GateResource => IsContinuous ? MinStartResource : ResourceCost;

    public bool RequiresCharge => !IsContinuous && ChargeSeconds > 0f;
}

/// <summary>Why a cast was accepted or refused.</summary>
public enum CastRejection
{
    Accepted = 0,

    /// <summary>No ability is equipped in that slot.</summary>
    EmptySlot = 1,

    /// <summary>The slot is still cooling down.</summary>
    OnCooldown = 2,

    /// <summary>Not enough resource to pay the cost, or to start a stream.</summary>
    InsufficientResource = 3,

    /// <summary>A cast or charge is already in progress in that slot.</summary>
    AlreadyCasting = 4,
}

/// <summary>Why a charge or stream ended.</summary>
public enum CastEndReason
{
    /// <summary>A charge reached full and the effect should fire.</summary>
    Completed = 0,

    /// <summary>Released, or cancelled by the caster.</summary>
    Released = 1,

    /// <summary>Interrupted by damage.</summary>
    Interrupted = 2,

    /// <summary>A continuous ability ran the caster dry.</summary>
    ResourceExhausted = 3,
}

/// <summary>A slot whose cooldown finished this tick.</summary>
public readonly record struct CooldownFinished(int Slot);

/// <summary>A charge or stream that ended this tick, and why.</summary>
/// <param name="Slot">The slot it was in.</param>
/// <param name="Reason">Why it ended.</param>
/// <param name="ElapsedSeconds">
/// How long it ran. For a stream this is what scales the cooldown; for a charge it is the
/// wind-up that was completed or lost.
/// </param>
public readonly record struct CastEnded(int Slot, CastEndReason Reason, float ElapsedSeconds);
