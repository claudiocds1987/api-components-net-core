using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using MercadoPago.Client;
using MercadoPago.Client.Payment;
using MercadoPago.Client.Preference;
using MercadoPago.Error;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ApiComponents.Infrastructure.Services;

public class MercadoPagoGateway : IPaymentGateway
{
    private readonly PaymentsOptions _options;
    private readonly ILogger<MercadoPagoGateway> _logger;

    public MercadoPagoGateway(IOptions<PaymentsOptions> options, ILogger<MercadoPagoGateway> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public string EffectiveMode => _options.ResolveEffectiveMode();
    public bool IsSimulated => false;

    public async Task<PaymentPreferenceResult> CreatePreferenceAsync(
        PaymentPreferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            throw new InvalidOperationException("Mercado Pago AccessToken no está configurado para el modo activo.");
        }

        // RequestOptions por llamada: evita mutar la propiedad estática global MercadoPagoConfig.AccessToken.
        var requestOptions = new RequestOptions
        {
            AccessToken = _options.AccessToken
        };

        var mpRequest = new PreferenceRequest
        {
            Items = request.Items.Select(i => new PreferenceItemRequest
            {
                Title = i.Title,
                Quantity = i.Quantity,
                UnitPrice = Math.Round(i.UnitPrice, 2),
                CurrencyId = i.CurrencyId
            }).ToList(),
            Payer = new PreferencePayerRequest
            {
                Email = string.IsNullOrWhiteSpace(request.PayerEmail)
                    ? "comprador-prueba@test.com"
                    : request.PayerEmail.Trim()
            },
            BackUrls = new PreferenceBackUrlsRequest
            {
                Success = request.ReturnUrl,
                Failure = request.ReturnUrl,
                Pending = request.ReturnUrl
            },
            AutoReturn = "approved",
            BinaryMode = true,
            ExternalReference = request.OrderId.ToString(),
            PaymentMethods = new PreferencePaymentMethodsRequest
            {
                ExcludedPaymentTypes = new List<PreferencePaymentTypeRequest>
                {
                    new() { Id = "ticket" }
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(request.NotificationUrl))
        {
            mpRequest.NotificationUrl = request.NotificationUrl;
        }

        var client = new PreferenceClient();
        MercadoPago.Resource.Preference.Preference preference;
        try
        {
            preference = await client.CreateAsync(mpRequest, requestOptions, cancellationToken);
        }
        catch (MercadoPagoApiException ex)
        {
            _logger.LogError(
                ex,
                "Mercado Pago API rechazó la creación de preferencia (OrderId={OrderId}, StatusCode={StatusCode}, Response={ApiResponse}).",
                request.OrderId,
                ex.StatusCode,
                ex.ApiResponse?.Content);
            throw;
        }

        var mode = EffectiveMode;
        // Con credenciales modernas de cuenta de prueba (APP_USR-), Mercado Pago recomienda InitPoint
        // (www.mercadopago.com.ar). sandbox.mercadopago.com.ar suele devolver service_error / payment_creation_failed.
        var useSandboxInitPoint =
            mode == PaymentModes.Sandbox &&
            _options.AccessToken.StartsWith("TEST-", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(preference.SandboxInitPoint);

        var checkoutUrl = useSandboxInitPoint
            ? preference.SandboxInitPoint!
            : preference.InitPoint ?? preference.SandboxInitPoint ?? string.Empty;

        var notice = mode == PaymentModes.Sandbox ? _options.BannerMessage : null;

        return new PaymentPreferenceResult(
            PreferenceId: preference.Id,
            CheckoutUrl: checkoutUrl,
            Mode: mode,
            IsSimulated: false,
            Notice: notice);
    }

    public async Task<PaymentInfoResult?> GetPaymentAsync(
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            throw new InvalidOperationException("Mercado Pago AccessToken no está configurado para consultar pagos.");
        }

        if (!long.TryParse(paymentId, out var numericPaymentId))
        {
            return null;
        }

        var requestOptions = new RequestOptions
        {
            AccessToken = _options.AccessToken
        };

        var client = new PaymentClient();
        var payment = await client.GetAsync(numericPaymentId, requestOptions, cancellationToken);
        if (payment == null)
        {
            return null;
        }

        return new PaymentInfoResult(
            PaymentId: payment.Id?.ToString() ?? paymentId,
            Status: payment.Status ?? string.Empty,
            ExternalReference: payment.ExternalReference,
            PreferenceId: null,
            TransactionAmount: payment.TransactionAmount ?? 0m,
            CurrencyId: payment.CurrencyId ?? string.Empty);
    }
}
