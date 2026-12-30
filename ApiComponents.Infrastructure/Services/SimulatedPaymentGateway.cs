using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using Microsoft.Extensions.Options;

namespace ApiComponents.Infrastructure.Services;

public class SimulatedPaymentGateway : IPaymentGateway
{
    private readonly PaymentsOptions _options;

    public SimulatedPaymentGateway(IOptions<PaymentsOptions> options)
    {
        _options = options.Value;
    }

    public string EffectiveMode => PaymentModes.Simulated;
    public bool IsSimulated => true;

    public Task<PaymentPreferenceResult> CreatePreferenceAsync(
        PaymentPreferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        var preferenceId = $"SIM-{Guid.NewGuid():N}";
        var separator = request.ReturnUrl.Contains('?') ? '&' : '?';
        var checkoutUrl =
            $"{request.ReturnUrl}{separator}status=approved" +
            $"&preference_id={Uri.EscapeDataString(preferenceId)}" +
            $"&external_reference={Uri.EscapeDataString(request.OrderId.ToString())}";

        var result = new PaymentPreferenceResult(
            PreferenceId: preferenceId,
            CheckoutUrl: checkoutUrl,
            Mode: EffectiveMode,
            IsSimulated: true,
            Notice: _options.BannerMessage);

        return Task.FromResult(result);
    }

    public Task<PaymentInfoResult?> GetPaymentAsync(
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        // En modo simulado no se realizan consultas externas a Mercado Pago.
        return Task.FromResult<PaymentInfoResult?>(null);
    }
}
