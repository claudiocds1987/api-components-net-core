namespace ApiComponents.Application.Interfaces;

public record PaymentPreferenceRequest(
    int OrderId,
    string PayerEmail,
    List<PaymentPreferenceItem> Items,
    string CurrencyId,
    string ReturnUrl,
    string? NotificationUrl);

public record PaymentPreferenceItem(
    string Title,
    int Quantity,
    decimal UnitPrice,
    string CurrencyId);

public record PaymentPreferenceResult(
    string PreferenceId,
    string CheckoutUrl,
    string Mode,
    bool IsSimulated,
    string? Notice);

public record PaymentInfoResult(
    string PaymentId,
    string Status,
    string? ExternalReference,
    string? PreferenceId,
    decimal TransactionAmount,
    string CurrencyId);

public interface IPaymentGateway
{
    string EffectiveMode { get; }
    bool IsSimulated { get; }

    Task<PaymentPreferenceResult> CreatePreferenceAsync(
        PaymentPreferenceRequest request,
        CancellationToken cancellationToken = default);

    Task<PaymentInfoResult?> GetPaymentAsync(
        string paymentId,
        CancellationToken cancellationToken = default);
}
