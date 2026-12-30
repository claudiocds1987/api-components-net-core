using ApiComponents.Application.Options;
using ApiComponents.Application.Repositories;
using MediatR;
using Microsoft.Extensions.Options;

namespace ApiComponents.Application.Features.Orders.Commands;

public record CancelExpiredOrdersCommand(int ExpirationMinutes = 15) : IRequest<Unit>;

public class CancelExpiredOrdersCommandHandler : IRequestHandler<CancelExpiredOrdersCommand, Unit>
{
    private readonly IOrderRepository _orderRepository;
    private readonly IProductRepository _productRepository;
    private readonly PaymentsOptions _options;

    public CancelExpiredOrdersCommandHandler(
        IOrderRepository orderRepository,
        IProductRepository productRepository,
        IOptions<PaymentsOptions> options)
    {
        _orderRepository = orderRepository;
        _productRepository = productRepository;
        _options = options.Value;
    }

    /// <summary>
    /// Cancela órdenes pendientes que superaron el tiempo límite y restaura el stock reservado
    /// revalidando el estado dentro de la transacción para evitar doble restauración.
    /// </summary>
    public async Task<Unit> Handle(CancelExpiredOrdersCommand request, CancellationToken cancellationToken)
    {
        var expirationTime = DateTime.UtcNow.AddMinutes(-request.ExpirationMinutes);
        var expiredOrders = await _orderRepository.GetExpiredPendingOrdersAsync(expirationTime, cancellationToken);

        foreach (var order in expiredOrders)
        {
            try
            {
                await _orderRepository.ExecuteInTransactionAsync(async () =>
                {
                    // Revalidamos estado y detalles dentro de la transacción (evita race condition).
                    var freshOrder = await _orderRepository.GetOrderByIdAsync(order.id, cancellationToken);
                    if (freshOrder == null || freshOrder.status != "Pending" || freshOrder.createdAt >= expirationTime)
                    {
                        return Unit.Value;
                    }

                    var stockWasReserved = !freshOrder.isSimulated || _options.ReserveStockInDemo;
                    if (stockWasReserved)
                    {
                        foreach (var detail in freshOrder.orderDetails)
                        {
                            await _productRepository.RestoreProductStock(detail.productId, detail.quantity, cancellationToken);
                        }
                    }

                    var transitioned = await _orderRepository.TryTransitionStatusAsync(
                        freshOrder.id,
                        "Pending",
                        "Cancelled",
                        cancellationToken: cancellationToken);

                    if (transitioned)
                    {
                        await _orderRepository.SaveChangesAsync(cancellationToken);
                    }

                    return Unit.Value;
                }, cancellationToken);
            }
            catch (Exception ex) when (ex.GetType().Name == "DbUpdateConcurrencyException")
            {
                // Otra instancia o un webhook actualizó la orden en paralelo; se omite con seguridad.
            }
        }

        return Unit.Value;
    }
}
