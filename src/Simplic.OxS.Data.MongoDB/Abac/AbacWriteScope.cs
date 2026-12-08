using MongoDB.Bson;

namespace Simplic.OxS.Data.MongoDB.Abac;

/// <summary>
/// The write action a request was admitted for, and the resource conditions that come with it. Opened per request by
/// the ABAC write filter of <c>Simplic.OxS.Server</c>. Repositories enforce the conditions for documents of exactly
/// this action; other types the request changes on the side (e.g. the tour of a saved shipment) are not checked.
/// </summary>
public sealed class AbacWriteScope : IDisposable
{
    private static readonly AsyncLocal<AbacWriteScope?> Ambient = new();

    private readonly AbacWriteScope? outer;

    private AbacWriteScope(string action, BsonDocument? conditions)
    {
        Action = action;
        Conditions = conditions;
        outer = Ambient.Value;
    }

    /// <summary>The scope of the current async flow, or <c>null</c>.</summary>
    public static AbacWriteScope? Current => Ambient.Value;

    /// <summary>The admitted action, e.g. <c>oxs:contract.order:write</c>.</summary>
    public string Action { get; }

    /// <summary>MongoDB filter every written document must match; <c>null</c> = unrestricted.</summary>
    public BsonDocument? Conditions { get; }

    /// <summary>Opens a scope for the current async flow until it is disposed.</summary>
    public static AbacWriteScope Begin(string action, BsonDocument? conditions)
        => Ambient.Value = new AbacWriteScope(action, conditions);

    /// <inheritdoc/>
    public void Dispose() => Ambient.Value = outer;
}
