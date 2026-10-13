namespace Notification.Domain;

/// <summary>
/// Local copies of the wire contracts Wallet and Payment publish
/// (Wallet.Domain/WalletDebited.cs, WalletCredited.cs; Payment.Domain/PaymentCaptured.cs,
/// PaymentFailed.cs) - deliberately NOT a shared assembly reference to those
/// services' Domain projects. Microservices don't share compiled domain types
/// across service boundaries (docs/Coding-Standards.md); the event's JSON shape is
/// the actual contract (locked down for the publisher's side in
/// Payment.Tests/NotificationContractTests.cs, Day 37), and this is Notification's
/// own understanding of that contract. If a publisher's event shape changes, these
/// need a corresponding update - the coordination cost any two independently
/// deployable services accept for a shared wire contract, same as a REST API
/// consumer keeping its client in sync with a provider's OpenAPI spec.
/// </summary>
public record WalletDebitedEvent(Guid AccountId, decimal Amount, string Reference, string IdempotencyKey, DateTime OccurredAtUtc);

public record WalletCreditedEvent(Guid AccountId, decimal Amount, string Reference, string IdempotencyKey, DateTime OccurredAtUtc);

public record PaymentCapturedEvent(Guid PaymentId, Guid AccountId, decimal Amount, string Reference, DateTime OccurredAtUtc);

public record PaymentFailedEvent(
    Guid PaymentId, Guid AccountId, decimal Amount, string Reference, string FailureReason, DateTime OccurredAtUtc);
