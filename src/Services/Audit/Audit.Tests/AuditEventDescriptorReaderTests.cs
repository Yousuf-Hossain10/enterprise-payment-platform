using Audit.Application;

namespace Audit.Tests;

public class AuditEventDescriptorReaderTests
{
    [Fact]
    public void A_payment_event_is_about_the_payment_not_the_account()
    {
        var paymentId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var payload = $$"""{"PaymentId":"{{paymentId}}","AccountId":"{{accountId}}","Amount":40.0,"OccurredAtUtc":"2026-11-27T10:30:00Z"}""";

        var descriptor = AuditEventDescriptorReader.Read(payload);

        Assert.Equal(paymentId.ToString(), descriptor.EntityId);
    }

    [Fact]
    public void A_wallet_event_is_about_the_account()
    {
        var accountId = Guid.NewGuid();
        var payload = $$"""{"AccountId":"{{accountId}}","Amount":10.0,"Reference":"r","IdempotencyKey":"k","OccurredAtUtc":"2026-11-27T10:30:00Z"}""";

        Assert.Equal(accountId.ToString(), AuditEventDescriptorReader.Read(payload).EntityId);
    }

    [Fact]
    public void OccurredAtUtc_is_read_and_normalised_to_utc()
    {
        var payload = """{"AccountId":"a","OccurredAtUtc":"2026-11-27T12:30:00+02:00"}""";

        var occurred = AuditEventDescriptorReader.Read(payload).OccurredAtUtc;

        Assert.Equal(new DateTime(2026, 11, 27, 10, 30, 0, DateTimeKind.Utc), occurred);
        Assert.Equal(DateTimeKind.Utc, occurred!.Value.Kind);
    }

    [Fact]
    public void Property_names_match_case_insensitively_so_a_camelCase_publisher_still_works()
    {
        var payload = """{"paymentId":"p-1","occurredAtUtc":"2026-11-27T10:30:00Z"}""";

        var descriptor = AuditEventDescriptorReader.Read(payload);

        Assert.Equal("p-1", descriptor.EntityId);
        Assert.NotNull(descriptor.OccurredAtUtc);
    }

    [Theory]
    [InlineData("""{"Something":"else"}""")]
    [InlineData("""{"PaymentId":""}""")]
    [InlineData("""{"PaymentId":42}""")]
    [InlineData("[]")]
    [InlineData("\"just a string\"")]
    [InlineData("not json at all")]
    [InlineData("")]
    public void Unrecognised_or_malformed_payloads_yield_the_unknown_entity_without_throwing(string payload)
    {
        var descriptor = AuditEventDescriptorReader.Read(payload);

        Assert.Equal(AuditEventDescriptorReader.UnknownEntityId, descriptor.EntityId);
        Assert.Null(descriptor.OccurredAtUtc);
    }

    [Fact]
    public void A_missing_or_unparseable_timestamp_yields_null_rather_than_failing()
    {
        Assert.Null(AuditEventDescriptorReader.Read("""{"AccountId":"a"}""").OccurredAtUtc);
        Assert.Null(AuditEventDescriptorReader.Read("""{"AccountId":"a","OccurredAtUtc":"yesterday-ish"}""").OccurredAtUtc);
    }
}
