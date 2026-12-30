using System.Security.Cryptography;
using System.Text;
using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using ApiComponents.Application.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ApiComponents.Application.Features.Orders.Commands;

public record WebhookProcessingResult(bool IsAuthorized, bool Processed, string Message);

public record ProcessMercadoPagoWebhookCommand(
    string? SignatureHeader,
    string? RequestIdHeader,
    string? DataId,
    string? EventType) : IRequest<WebhookProcessingResult>;

public class ProcessMercadoPagoWebhookCommandHandler : IRequestHandler<ProcessMercadoPagoWebhookCommand, WebhookProcessingResult>
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly IPaymentGateway _paymentGateway;
    private readonly PaymentsOptions _options;
    private readonly ILogger<ProcessMercadoPagoWebhookCommandHandler> _logger;

    public ProcessMercadoPagoWebhookCommandHandler(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IPaymentGateway paymentGateway,
        IOptions<PaymentsOptions> options,
        ILogger<ProcessMercadoPagoWebhookCommandHandler> logger)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _paymentGateway = paymentGateway;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<WebhookProcessingResult> Handle(ProcessMercadoPagoWebhookCommand request, CancellationToken cancellationToken)
    {
        if (_paymentGateway.IsSimulated || _options.ResolveEffectiveMode() == PaymentModes.Disabled)
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: "Webhook ignorado en modo simulado o deshabilitado.");
        }

        if (string.IsNullOrWhiteSpace(_options.WebhookSecret))
        {
            _logger.LogWarning("Webhook rechazado: Payments:WebhookSecret no está configurado.");
            return new WebhookProcessingResult(IsAuthorized: false, Processed: false, Message: "Webhook secret no configurado.");
        }

        if (!ValidateSignature(request.SignatureHeader, request.RequestIdHeader, request.DataId, _options.WebhookSecret))
        {
            _logger.LogWarning("Webhook rechazado: firma HMAC-SHA256 inválida.");
            return new WebhookProcessingResult(IsAuthorized: false, Processed: false, Message: "Firma inválida.");
        }

        if (!string.Equals(request.EventType, "payment", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(request.EventType))
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: $"Evento '{request.EventType}' ignorado.");
        }

        if (string.IsNullOrWhiteSpace(request.DataId))
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: "data.id ausente.");
        }

        var paymentInfo = await _paymentGateway.GetPaymentAsync(request.DataId, cancellationToken);
        if (paymentInfo == null)
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: "Pago no encontrado en Mercado Pago.");
        }

        if (string.IsNullOrWhiteSpace(paymentInfo.ExternalReference) || !int.TryParse(paymentInfo.ExternalReference, out int orderId))
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: "external_reference inválido.");
        }

        var targetStatus = paymentInfo.Status?.Trim().ToLowerInvariant() switch
        {
            "approved" => "Approved",
            "rejected" => "Rejected",
            "cancelled" or "refunded" or "charged_back" => "Cancelled",
            _ => "Pending"
        };

        if (targetStatus == "Pending")
        {
            return new WebhookProcessingResult(IsAuthorized: true, Processed: false, Message: "El pago sigue pendiente.");
        }

        var processed = await _orderRepository.ExecuteInTransactionAsync(async () =>
        {
            var order = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            if (order == null || order.isSimulated)
            {
                return false;
            }

            if (order.status != "Pending")
            {
                // Idempotencia: ya procesada anteriormente.
                return false;
            }

            if (!string.Equals(paymentInfo.CurrencyId, _options.CurrencyId, StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(paymentInfo.TransactionAmount - order.totalAmount) > 0.01m)
            {
                _logger.LogWarning(
                    "Webhook: discrepancia en orden {OrderId}. Esperado {ExpectedAmount} {ExpectedCurrency}, recibido {ActualAmount} {ActualCurrency}.",
                    orderId, order.totalAmount, _options.CurrencyId, paymentInfo.TransactionAmount, paymentInfo.CurrencyId);
                return false;
            }

            if (!string.IsNullOrWhiteSpace(paymentInfo.PreferenceId) &&
                !string.IsNullOrWhiteSpace(order.preferenceId) &&
                !string.Equals(paymentInfo.PreferenceId, order.preferenceId, StringComparison.Ordinal))
            {
                _logger.LogWarning("Webhook: preferenceId no coincide para orden {OrderId}.", orderId);
                return false;
            }

            if (targetStatus is "Rejected" or "Cancelled")
            {
                foreach (var detail in order.orderDetails)
                {
                    await _productRepository.RestoreProductStock(detail.productId, detail.quantity, cancellationToken);
                }
            }

            var updated = await _orderRepository.TryTransitionStatusAsync(
                orderId,
                "Pending",
                targetStatus,
                mpPaymentId: paymentInfo.PaymentId,
                cancellationToken);

            if (updated)
            {
                await _orderRepository.SaveChangesAsync(cancellationToken);
            }

            return updated;
        }, cancellationToken);

        return new WebhookProcessingResult(
            IsAuthorized: true,
            Processed: processed,
            Message: processed ? $"Orden {orderId} actualizada a {targetStatus}." : $"Orden {orderId} sin cambios (idempotente o inválida).");
    }

    public static bool ValidateSignature(string? signatureHeader, string? requestIdHeader, string? dataId, string secret)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        string? ts = null;
        string? v1 = null;

        foreach (var part in signatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;

            if (kv[0].Equals("ts", StringComparison.OrdinalIgnoreCase))
                ts = kv[1].Trim();
            else if (kv[0].Equals("v1", StringComparison.OrdinalIgnoreCase))
                v1 = kv[1].Trim().ToLowerInvariant();
        }

        if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(v1))
        {
            return false;
        }

        var manifestParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(dataId))
            manifestParts.Add($"id:{dataId.Trim().ToLowerInvariant()};");
        if (!string.IsNullOrWhiteSpace(requestIdHeader))
            manifestParts.Add($"request-id:{requestIdHeader.Trim()};");
        manifestParts.Add($"ts:{ts};");

        var manifest = string.Concat(manifestParts);
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var dataBytes = Encoding.UTF8.GetBytes(manifest);

        using var hmac = new HMACSHA256(keyBytes);
        var computedHash = hmac.ComputeHash(dataBytes);
        var expectedHex = Convert.ToHexString(computedHash).ToLowerInvariant();

        var expectedBytes = Encoding.ASCII.GetBytes(expectedHex);
        var receivedBytes = Encoding.ASCII.GetBytes(v1);

        return expectedBytes.Length == receivedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes);
    }
}
