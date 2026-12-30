using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using ApiComponents.Application.Repositories;
using MediatR;
using Microsoft.Extensions.Options;

namespace ApiComponents.Application.Features.Orders.Commands;

public record ProcessPaymentReturnCommand(
    string? Status,
    string? PreferenceId,
    string? ExternalReference,
    string? PaymentId,
    string Host) : IRequest<string>;

public class ProcessPaymentReturnCommandHandler : IRequestHandler<ProcessPaymentReturnCommand, string>
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly IPaymentGateway _paymentGateway;
    private readonly PaymentsOptions _options;

    public ProcessPaymentReturnCommandHandler(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IPaymentGateway paymentGateway,
        IOptions<PaymentsOptions> options)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _paymentGateway = paymentGateway;
        _options = options.Value;
    }

    public async Task<string> Handle(ProcessPaymentReturnCommand request, CancellationToken cancellationToken)
    {
        string resultStatus = "pending";
        bool isSimulatedOrder = _paymentGateway.IsSimulated;

        if (!string.IsNullOrWhiteSpace(request.ExternalReference) && int.TryParse(request.ExternalReference, out int orderId))
        {
            var order = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            if (order != null)
            {
                isSimulatedOrder = order.isSimulated;

                if (order.isSimulated)
                {
                    resultStatus = await HandleSimulatedOrderReturnAsync(order.id, order.preferenceId, request, cancellationToken);
                }
                else
                {
                    resultStatus = await HandleMercadoPagoOrderReturnAsync(order.id, order.totalAmount, request.PaymentId, cancellationToken);
                }
            }
        }

        string frontendUrl = ResolveFrontendBaseUrl(request.Host);
        var encodedStatus = Uri.EscapeDataString(resultStatus);
        var encodedPreferenceId = Uri.EscapeDataString(request.PreferenceId ?? string.Empty);
        var encodedPaymentRef = Uri.EscapeDataString(!string.IsNullOrWhiteSpace(request.PaymentId)
            ? request.PaymentId
            : (request.ExternalReference ?? string.Empty));
        var encodedSimulated = isSimulatedOrder ? "true" : "false";

        return $"{frontendUrl}/#/payment-result?status={encodedStatus}&preference_id={encodedPreferenceId}&payment_id={encodedPaymentRef}&simulated={encodedSimulated}";
    }

    private async Task<string> HandleSimulatedOrderReturnAsync(
        int orderId,
        string? expectedPreferenceId,
        ProcessPaymentReturnCommand request,
        CancellationToken cancellationToken)
    {
        // En modo simulado solo permitimos transiciones explícitas sobre órdenes marcadas como isSimulated == true.
        if (!string.IsNullOrWhiteSpace(expectedPreferenceId) &&
            !string.IsNullOrWhiteSpace(request.PreferenceId) &&
            !string.Equals(expectedPreferenceId, request.PreferenceId, StringComparison.Ordinal))
        {
            return "rejected";
        }

        var normalizedStatus = request.Status?.Trim().ToLowerInvariant();
        var targetStatus = normalizedStatus switch
        {
            "approved" => "Approved",
            "rejected" or "cancelled" or "null" => "Rejected",
            _ => "Pending"
        };

        if (targetStatus == "Pending")
        {
            return "pending";
        }

        await _orderRepository.ExecuteInTransactionAsync(async () =>
        {
            var freshOrder = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            if (freshOrder == null || !freshOrder.isSimulated || freshOrder.status != "Pending")
            {
                return Unit.Value;
            }

            if (targetStatus == "Rejected" && _options.ReserveStockInDemo)
            {
                foreach (var detail in freshOrder.orderDetails)
                {
                    await _productRepository.RestoreProductStock(detail.productId, detail.quantity, cancellationToken);
                }
            }

            var updated = await _orderRepository.TryTransitionStatusAsync(orderId, "Pending", targetStatus, cancellationToken: cancellationToken);
            if (updated)
            {
                await _orderRepository.SaveChangesAsync(cancellationToken);
            }

            return Unit.Value;
        }, cancellationToken);

        return targetStatus.ToLowerInvariant();
    }

    private async Task<string> HandleMercadoPagoOrderReturnAsync(
        int orderId,
        decimal expectedTotalAmount,
        string? paymentId,
        CancellationToken cancellationToken)
    {
        // En Sandbox/Live NO confiamos en el parámetro 'status' del query string.
        // Solo actualizamos si consultamos el pago real en Mercado Pago.
        if (string.IsNullOrWhiteSpace(paymentId) || _paymentGateway.IsSimulated)
        {
            var current = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            return current?.status?.ToLowerInvariant() ?? "pending";
        }

        var paymentInfo = await _paymentGateway.GetPaymentAsync(paymentId, cancellationToken);
        if (paymentInfo == null)
        {
            var current = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            return current?.status?.ToLowerInvariant() ?? "pending";
        }

        if (!string.Equals(paymentInfo.ExternalReference, orderId.ToString(), StringComparison.Ordinal) ||
            !string.Equals(paymentInfo.CurrencyId, _options.CurrencyId, StringComparison.OrdinalIgnoreCase) ||
            Math.Abs(paymentInfo.TransactionAmount - expectedTotalAmount) > 0.01m)
        {
            return "rejected";
        }

        var targetStatus = MapMercadoPagoStatus(paymentInfo.Status);
        if (targetStatus == "Pending")
        {
            return "pending";
        }

        await _orderRepository.ExecuteInTransactionAsync(async () =>
        {
            var freshOrder = await _orderRepository.GetOrderByIdAsync(orderId, cancellationToken);
            if (freshOrder == null || freshOrder.status != "Pending")
            {
                return Unit.Value;
            }

            if (targetStatus is "Rejected" or "Cancelled")
            {
                foreach (var detail in freshOrder.orderDetails)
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

            return Unit.Value;
        }, cancellationToken);

        return targetStatus.ToLowerInvariant();
    }

    private string ResolveFrontendBaseUrl(string host)
    {
        if (!string.IsNullOrWhiteSpace(_options.FrontendBaseUrl))
        {
            return _options.FrontendBaseUrl.Trim().TrimEnd('/');
        }

        return host.Contains("localhost", StringComparison.OrdinalIgnoreCase)
            ? "http://localhost:5000"
            : "https://productos.runasp.net";
    }

    private static string MapMercadoPagoStatus(string? mpStatus)
    {
        return mpStatus?.Trim().ToLowerInvariant() switch
        {
            "approved" => "Approved",
            "rejected" => "Rejected",
            "cancelled" or "refunded" or "charged_back" => "Cancelled",
            _ => "Pending"
        };
    }
}
