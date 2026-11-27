using BuildingBlocks.Common;

namespace Payment.Application;

public record GetPaymentByIdQuery(Guid PaymentId, Guid CallerId);

public class GetPaymentByIdQueryHandler
{
    private readonly IPaymentRepository _payments;

    public GetPaymentByIdQueryHandler(IPaymentRepository payments) => _payments = payments;

    public async Task<Result<Payment.Domain.Payment>> HandleAsync(
        GetPaymentByIdQuery query, CancellationToken cancellationToken)
    {
        var payment = await _payments.GetByIdAsync(query.PaymentId, cancellationToken);
        // Someone else's payment is reported exactly like a missing one (see PaymentErrors.PaymentNotFound).
        return payment is null || payment.OwnerId != query.CallerId
            ? Result<Payment.Domain.Payment>.Failure(PaymentErrors.PaymentNotFound)
            : Result<Payment.Domain.Payment>.Success(payment);
    }
}
