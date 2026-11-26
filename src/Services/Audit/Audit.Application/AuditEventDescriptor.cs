using System.Text.Json;

namespace Audit.Application;

/// <summary>What the audit log needs to know about an event, extracted from its payload.</summary>
public sealed record AuditEventDescriptor(string EntityId, DateTime? OccurredAtUtc);

/// <summary>
/// Pulls the entity id and occurrence time out of an event payload without knowing the
/// event type. Audit binds to every event on the exchange ("#"), including types that did
/// not exist when this service was written, so it cannot depend on each service's event
/// contracts; it relies on the platform convention that an event names the thing it is
/// about with an "...Id" property and carries "OccurredAtUtc".
///
/// Never throws on content: an audit log that rejected a malformed or unrecognised event
/// would be silently incomplete, which defeats its purpose. Such events are still recorded
/// (the raw payload is always kept) with <see cref="UnknownEntityId"/>.
/// </summary>
public static class AuditEventDescriptorReader
{
    public const string UnknownEntityId = "unknown";

    // The primary entity first: PaymentCaptured carries both PaymentId and AccountId and is
    // about the payment; WalletDebited carries only AccountId. Add new identifiers here.
    private static readonly string[] EntityIdProperties = ["PaymentId", "AccountId", "UserId", "EntityId"];

    public static AuditEventDescriptor Read(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return new AuditEventDescriptor(UnknownEntityId, null);

            return new AuditEventDescriptor(
                ReadEntityId(document.RootElement),
                ReadOccurredAt(document.RootElement));
        }
        catch (JsonException)
        {
            return new AuditEventDescriptor(UnknownEntityId, null);
        }
    }

    private static string ReadEntityId(JsonElement root)
    {
        foreach (var name in EntityIdProperties)
        {
            if (TryGetPropertyIgnoreCase(root, name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }

        return UnknownEntityId;
    }

    private static DateTime? ReadOccurredAt(JsonElement root)
    {
        if (TryGetPropertyIgnoreCase(root, "OccurredAtUtc", out var value)
            && value.ValueKind == JsonValueKind.String
            && value.TryGetDateTime(out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        return null;
    }

    // Outbox payloads are PascalCase today (System.Text.Json default); matching case-insensitively
    // keeps this working if a service later switches to camelCase.
    private static bool TryGetPropertyIgnoreCase(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
