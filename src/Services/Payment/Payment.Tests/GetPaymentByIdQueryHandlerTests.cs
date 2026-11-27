using NSubstitute;
using Payment.Application;

namespace Payment.Tests;

public class GetPaymentByIdQueryHandlerTests
{
    [Fact]
    public async Task The_owner_can_read_their_payment()
    {
        var payments = Substitute.For<IPaymentRepository>();
        var payment = new Payment.Domain.Payment { Id = Guid.NewGuid(), OwnerId = TestData.Owner };
        payments.GetByIdAsync(payment.Id, Arg.Any<CancellationToken>()).Returns(payment);

        var result = await new GetPaymentByIdQueryHandler(payments)
            .HandleAsync(new GetPaymentByIdQuery(payment.Id, TestData.Owner), CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Someone_elses_payment_is_reported_exactly_like_a_missing_one()
    {
        var payments = Substitute.For<IPaymentRepository>();
        var theirs = new Payment.Domain.Payment { Id = Guid.NewGuid(), OwnerId = TestData.Owner };
        payments.GetByIdAsync(theirs.Id, Arg.Any<CancellationToken>()).Returns(theirs);
        var sut = new GetPaymentByIdQueryHandler(payments);

        var forbidden = await sut.HandleAsync(new GetPaymentByIdQuery(theirs.Id, TestData.Stranger), CancellationToken.None);
        var missing = await sut.HandleAsync(new GetPaymentByIdQuery(Guid.NewGuid(), TestData.Stranger), CancellationToken.None);

        Assert.False(forbidden.IsSuccess);
        Assert.Equal(PaymentErrors.PaymentNotFound, forbidden.Error);
        Assert.Equal(missing.Error, forbidden.Error);
    }
}
