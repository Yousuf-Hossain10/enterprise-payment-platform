using BuildingBlocks.Common;
using NSubstitute;
using Payment.Application;
using Payment.Domain;

namespace Payment.Tests;

public class CapturePaymentCommandHandlerTests
{
    private static CapturePaymentCommandHandler CreateSut(
        out IPaymentRepository payments, out IWalletClient walletClient)
    {
        payments = Substitute.For<IPaymentRepository>();
        walletClient = Substitute.For<IWalletClient>();
        return new CapturePaymentCommandHandler(payments, walletClient, new CapturePaymentCommandValidator());
    }

    private static Payment.Domain.Payment SamplePayment(Guid id, Guid accountId, decimal amount) => new()
    {
        Id = id,
        OwnerId = TestData.Owner,
        AccountId = accountId,
        Amount = amount,
        Reference = "order-1",
        IdempotencyKey = "seed-key",
        CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public async Task Succeeds_AndCapturesPayment_WhenWalletDebitSucceeds()
    {
        var paymentId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        var payment = SamplePayment(paymentId, accountId, 40m);
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(payment);
        walletClient.DebitAsync(
                accountId, 40m, "idem-1", paymentId.ToString(), "token-1", Arg.Any<CancellationToken>())
            .Returns(Result<decimal>.Success(60m));

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", "token-1", TestData.Owner), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Captured, result.Value!.Status);
        payments.Received(1).EnqueueEvent("PaymentCaptured", Arg.Is<PaymentCaptured>(e =>
            e.PaymentId == paymentId && e.AccountId == accountId && e.Amount == 40m));
        await payments.Received(1).SaveAsync(payment, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fails_AndMarksPaymentFailed_WhenWalletDebitFails()
    {
        var paymentId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        var payment = SamplePayment(paymentId, accountId, 40m);
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(payment);
        walletClient.DebitAsync(
                accountId, 40m, "idem-1", paymentId.ToString(), null, Arg.Any<CancellationToken>())
            .Returns(Result<decimal>.Failure("Insufficient funds."));

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", BearerToken: null, CallerId: TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Insufficient funds.", result.Error);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Equal("Insufficient funds.", payment.FailureReason);
        payments.Received(1).EnqueueEvent("PaymentFailed", Arg.Is<PaymentFailed>(e =>
            e.PaymentId == paymentId && e.AccountId == accountId && e.FailureReason == "Insufficient funds."));
        await payments.Received(1).SaveAsync(payment, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fails_WhenPaymentDoesNotExist()
    {
        var paymentId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns((Payment.Domain.Payment?)null);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", null, TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
        await walletClient.DidNotReceiveWithAnyArgs().DebitAsync(
            default, default, default!, default!, default, default);
        await payments.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Theory]
    [InlineData(PaymentStatus.Captured)]
    [InlineData(PaymentStatus.Settled)]
    [InlineData(PaymentStatus.Refunded)]
    public async Task Replaying_a_capture_of_an_already_captured_payment_succeeds_without_touching_the_wallet(PaymentStatus status)
    {
        var paymentId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        var payment = SamplePayment(paymentId, Guid.NewGuid(), 40m);
        payment.MarkAuthorized();
        payment.MarkCaptured();
        if (status is PaymentStatus.Settled or PaymentStatus.Refunded)
            payment.MarkSettled();
        if (status == PaymentStatus.Refunded)
            payment.MarkRefunded();
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(payment);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", null, TestData.Owner), CancellationToken.None);

        // A retried capture (dropped response, double click) must report the same outcome, not an error.
        Assert.True(result.IsSuccess);
        Assert.Equal(status, result.Value!.Status);
        await walletClient.DidNotReceiveWithAnyArgs().DebitAsync(
            default, default, default!, default!, default, default);
        await payments.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Fact]
    public async Task Replaying_a_capture_of_an_already_failed_payment_repeats_the_failure_reason_without_touching_the_wallet()
    {
        var paymentId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        var payment = SamplePayment(paymentId, Guid.NewGuid(), 40m);
        payment.MarkAuthorized();
        payment.MarkFailed("Insufficient funds.");
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(payment);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", null, TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("Insufficient funds.", result.Error);
        await walletClient.DidNotReceiveWithAnyArgs().DebitAsync(
            default, default, default!, default!, default, default);
        await payments.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Fact]
    public async Task Fails_WithoutSaving_WhenPaymentIsInAStateFromWhichItCannotBeAuthorized()
    {
        var paymentId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        var payment = SamplePayment(paymentId, Guid.NewGuid(), 40m);
        payment.MarkAuthorized(); // Authorized -> Authorized is not a legal transition
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(payment);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", null, TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        await walletClient.DidNotReceiveWithAnyArgs().DebitAsync(
            default, default, default!, default!, default, default);
        await payments.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Fails_ForEmptyIdempotencyKey(string idempotencyKey)
    {
        var sut = CreateSut(out _, out _);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(Guid.NewGuid(), idempotencyKey, null, TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Fails_ForEmptyPaymentId()
    {
        var sut = CreateSut(out _, out _);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(Guid.Empty, "idem-1", null, TestData.Owner), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Refuses_to_capture_another_users_payment_exactly_as_if_it_did_not_exist()
    {
        var paymentId = Guid.NewGuid();
        var sut = CreateSut(out var payments, out var walletClient);
        payments.GetByIdAsync(paymentId, Arg.Any<CancellationToken>()).Returns(SamplePayment(paymentId, Guid.NewGuid(), 40m));

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(paymentId, "idem-1", "token", TestData.Stranger), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(PaymentErrors.PaymentNotFound, result.Error);
        await walletClient.DidNotReceiveWithAnyArgs().DebitAsync(default, default, default!, default!, default, default);
        await payments.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Fact]
    public async Task Rejects_a_command_with_no_caller()
    {
        var sut = CreateSut(out _, out _);

        var result = await sut.HandleAsync(
            new CapturePaymentCommand(Guid.NewGuid(), "idem-1", null, Guid.Empty), CancellationToken.None);

        Assert.False(result.IsSuccess);
    }
}
