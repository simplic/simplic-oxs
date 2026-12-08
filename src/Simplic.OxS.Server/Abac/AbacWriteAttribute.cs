namespace Simplic.OxS.Server.Abac;

/// <summary>
/// The ABAC write action of a controller or of one of its actions, e.g. <c>oxs:contract.order:write</c>. It covers
/// creating, changing and deleting, and applies to every action that does not answer <c>GET</c>, <c>HEAD</c> or
/// <c>OPTIONS</c>. An attribute on the action replaces the one of the controller.
/// Enforced by <see cref="AbacWriteFilter"/> when the service uses ABAC.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AbacWriteAttribute : Attribute, IAbacWriteMetadata
{
    /// <summary>Initializes a new instance of <see cref="AbacWriteAttribute"/>.</summary>
    /// <param name="action">The write action</param>
    public AbacWriteAttribute(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        Action = action;
    }

    /// <inheritdoc/>
    public string Action { get; }
}

/// <summary>
/// Marks a controller or action that needs no write permission although it does not answer <c>GET</c>, e.g. a search
/// by <c>POST</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AbacNoWriteAttribute : Attribute, IAbacWriteMetadata
{
    /// <summary>Initializes a new instance of <see cref="AbacNoWriteAttribute"/>.</summary>
    /// <param name="reason">Why no write permission is needed</param>
    public AbacNoWriteAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Why no write permission is needed.</summary>
    public string Reason { get; }

    /// <inheritdoc/>
    public string? Action => null;
}

/// <summary>Endpoint metadata read by <see cref="AbacWriteFilter"/>.</summary>
public interface IAbacWriteMetadata
{
    /// <summary>The required write action; <c>null</c> = none.</summary>
    string? Action { get; }
}
