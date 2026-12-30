using ApiComponents.Application.DTOs;
using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using ApiComponents.Application.Repositories;
using ApiComponents.Domain.Models;
using MediatR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ApiComponents.Application.Features.Orders.Commands;

public record CheckoutOrderResult(
    string Id,
    string Mode,
    bool IsSimulated,
    string CheckoutUrl,
    string? Notice);

public record CheckoutOrderCommand(CartDto Cart) : IRequest<CheckoutOrderResult>;

public class CheckoutOrderCommandHandler : IRequestHandler<CheckoutOrderCommand, CheckoutOrderResult>
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly IPaymentGateway _paymentGateway;
    private readonly PaymentsOptions _options;
    private readonly IHostEnvironment _env;

    public CheckoutOrderCommandHandler(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IPaymentGateway paymentGateway,
        IOptions<PaymentsOptions> options,
        IHostEnvironment env)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _paymentGateway = paymentGateway;
        _options = options.Value;
        _env = env;
    }

    public async Task<CheckoutOrderResult> Handle(CheckoutOrderCommand request, CancellationToken cancellationToken)
    {
        var effectiveMode = _options.ResolveEffectiveMode();
        if (effectiveMode == PaymentModes.Disabled)
        {
            throw new InvalidOperationException("Los pagos están temporalmente deshabilitados.");
        }

        if (request.Cart == null || request.Cart.items == null || request.Cart.items.Count == 0)
        {
            throw new ArgumentException("El carrito no puede estar vacío.");
        }

        if (request.Cart.items.Count > _options.MaxItemsPerOrder)
        {
            throw new ArgumentException($"El pedido supera el máximo permitido de {_options.MaxItemsPerOrder} ítems distintos.");
        }

        if (request.Cart.items.Any(i => i.quantity <= 0))
        {
            throw new ArgumentException("La cantidad de cada producto debe ser mayor a cero.");
        }

        if (request.Cart.items.Any(i => i.quantity > _options.MaxItemQuantity))
        {
            throw new ArgumentException($"La cantidad máxima permitida por producto es {_options.MaxItemQuantity}.");
        }

        var isSimulated = _paymentGateway.IsSimulated;
        var shouldReserveStock = !isSimulated || _options.ReserveStockInDemo;

        var publicBaseUrl = ResolvePublicBaseUrl();
        var returnUrl = $"{publicBaseUrl}/api/orders/payment-return";
        string? notificationUrl = null;

        if (!isSimulated &&
            publicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !publicBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase))
        {
            notificationUrl = $"{publicBaseUrl}/api/orders/webhook";
        }

        return await _orderRepository.ExecuteInTransactionAsync(async () =>
        {
            var order = new Order
            {
                userId = request.Cart.userId,
                customerEmail = request.Cart.customerEmail,
                customerName = request.Cart.customerName,
                customerPhone = request.Cart.customerPhone,
                shippingAddress = request.Cart.shippingAddress,
                shippingCity = request.Cart.shippingCity,
                shippingZipCode = request.Cart.shippingZipCode,
                status = "Pending",
                paymentMode = effectiveMode,
                isSimulated = isSimulated,
                createdAt = DateTime.UtcNow,
                orderDetails = new List<OrderDetail>()
            };

            decimal totalAmount = 0;
            var preferenceItems = new List<PaymentPreferenceItem>();

            foreach (var item in request.Cart.items)
            {
                var product = await _productRepository.GetProduct(item.productId, cancellationToken);
                if (product == null)
                {
                    throw new KeyNotFoundException($"Producto con ID {item.productId} no encontrado en el catálogo.");
                }

                decimal realPrice = product.price;
                if (product.discountPercentage > 0)
                {
                    realPrice = product.price - (product.price * (product.discountPercentage / 100m));
                }

                realPrice = Math.Round(realPrice, 2);

                order.orderDetails.Add(new OrderDetail
                {
                    productId = item.productId,
                    quantity = item.quantity,
                    price = realPrice
                });

                totalAmount += realPrice * item.quantity;

                if (shouldReserveStock)
                {
                    await _productRepository.UpdateProductStock(item.productId, item.quantity, cancellationToken);
                }

                preferenceItems.Add(new PaymentPreferenceItem(
                    Title: product.title,
                    Quantity: item.quantity,
                    UnitPrice: realPrice,
                    CurrencyId: _options.CurrencyId));
            }

            if (totalAmount <= 0)
            {
                throw new ArgumentException("El monto total del pedido debe ser mayor a cero.");
            }

            if (totalAmount > _options.MaxOrderAmount)
            {
                throw new ArgumentException($"El monto total ({totalAmount:0.00} {_options.CurrencyId}) supera el límite máximo permitido ({_options.MaxOrderAmount:0.00} {_options.CurrencyId}).");
            }

            order.totalAmount = totalAmount;

            await _orderRepository.CreateAsync(order, cancellationToken);
            await _orderRepository.SaveChangesAsync(cancellationToken);

            var preference = await _paymentGateway.CreatePreferenceAsync(
                new PaymentPreferenceRequest(
                    OrderId: order.id,
                    PayerEmail: request.Cart.customerEmail?.Trim() ?? "comprador-prueba@test.com",
                    Items: preferenceItems,
                    CurrencyId: _options.CurrencyId,
                    ReturnUrl: returnUrl,
                    NotificationUrl: notificationUrl),
                cancellationToken);

            await _orderRepository.UpdatePreferenceAsync(
                order.id,
                preference.PreferenceId,
                preference.Mode,
                preference.IsSimulated,
                cancellationToken);
            await _orderRepository.SaveChangesAsync(cancellationToken);

            return new CheckoutOrderResult(
                Id: preference.PreferenceId,
                Mode: preference.Mode,
                IsSimulated: preference.IsSimulated,
                CheckoutUrl: preference.CheckoutUrl,
                Notice: preference.Notice);
        }, cancellationToken);
    }

    private string ResolvePublicBaseUrl()
    {
        if (!string.IsNullOrWhiteSpace(_options.PublicBaseUrl))
        {
            return _options.PublicBaseUrl.Trim().TrimEnd('/');
        }

        return _env.IsProduction()
            ? "https://apicomponents.runasp.net"
            : "https://localhost:44364";
    }
}
