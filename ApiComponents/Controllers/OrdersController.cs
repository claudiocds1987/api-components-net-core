using ApiComponents.Application.DTOs;
using ApiComponents.Application.Options;
using System.Security.Claims;
using System.Text.Json;

using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using ApiComponents.Application.Features.Orders.Commands;
using ApiComponents.Application.Features.Orders.Queries;

namespace ApiComponents.Controllers
{
    [ApiController]
    [Route("api/orders")]
    public class OrdersController : ControllerBase
    {
        private readonly ISender _sender;
        private readonly PaymentsOptions _paymentsOptions;

        public OrdersController(ISender sender, IOptions<PaymentsOptions> paymentsOptions)
        {
            _sender = sender;
            _paymentsOptions = paymentsOptions.Value;
        }

        /// <summary>
        /// Expone al frontend (Angular) la configuración pública no sensible de pagos/demo.
        /// </summary>
        [HttpGet("config")]
        [AllowAnonymous]
        public IActionResult GetPaymentConfig()
        {
            var effectiveMode = _paymentsOptions.ResolveEffectiveMode();
            return Ok(new
            {
                paymentMode = effectiveMode,
                isDemoMode = _paymentsOptions.IsDemoMode(),
                isLivePaymentsEnabled = effectiveMode == PaymentModes.Live,
                showTestBanner = _paymentsOptions.ShouldShowTestBanner(),
                bannerMessage = _paymentsOptions.BannerMessage,
                currency = _paymentsOptions.CurrencyId,
                maxOrderAmount = _paymentsOptions.MaxOrderAmount,
                maxItemQuantity = _paymentsOptions.MaxItemQuantity,
                maxItemsPerOrder = _paymentsOptions.MaxItemsPerOrder,
                reserveStockInDemo = _paymentsOptions.ReserveStockInDemo
            });
        }

        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetAllOrders(
            [FromQuery] int _page = 1,
            [FromQuery] int _limit = 25,
            [FromQuery] string _sort = "id",
            [FromQuery] string _order = "desc",
            [FromQuery(Name = "userEmail_like")] string? userEmail_like = null,
            [FromQuery] DateTime? createdAt_from = null,
            [FromQuery] DateTime? createdAt_to = null,
            CancellationToken cancellationToken = default)
        {
            var result = await _sender.Send(new GetAllOrdersQuery(_page, _limit, _sort, _order, userEmail_like, createdAt_from, createdAt_to), cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Obtiene los productos comprados y aprobados de un usuario registrado ("Mis Compras").
        /// </summary>
        /// <param name="userId">Identificador obligatorio del usuario comprador.</param>
        /// <param name="dateFrom">Fecha mínima de compra (opcional).</param>
        /// <param name="dateTo">Fecha máxima de compra (opcional).</param>
        /// <param name="categoryId">Filtro opcional por categoría del producto.</param>
        /// <param name="search">Filtro opcional por título del producto.</param>
        [HttpGet("my-purchases")]
        [Authorize]
        public async Task<IActionResult> GetMyPurchases(
            [FromQuery] int? userId,
            [FromQuery] DateTime? dateFrom = null,
            [FromQuery] DateTime? dateTo = null,
            [FromQuery] int? categoryId = null,
            [FromQuery] string? search = null,
            CancellationToken cancellationToken = default)
        {
            var isAdmin = User.IsInRole("Admin");
            var currentUserIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(currentUserIdClaim, out var currentUserId))
            {
                return Unauthorized();
            }

            if (!isAdmin)
            {
                if (userId.HasValue && userId.Value != currentUserId)
                {
                    return Forbid();
                }
                userId = currentUserId;
            }

            var result = await _sender.Send(
                new GetMyPurchasesQuery(userId, dateFrom, dateTo, categoryId, search),
                cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Obtiene el listado paginado de todos los productos comprados (usuarios registrados e invitados) para el panel de Administrador ("Compras").
        /// </summary>
        [HttpGet("admin/purchases")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetAdminPurchases(
            [FromQuery] int page = 1,
            [FromQuery] int size = 25,
            [FromQuery] int? userId = null,
            [FromQuery] string? email = null,
            [FromQuery] string? customerName = null,
            [FromQuery] DateTime? dateFrom = null,
            [FromQuery] DateTime? dateTo = null,
            [FromQuery] string? search = null,
            [FromQuery] string? status = null,
            CancellationToken cancellationToken = default)
        {
            var result = await _sender.Send(
                new GetAdminPurchasedItemsQuery(page, size, userId, email, customerName, dateFrom, dateTo, search, status),
                cancellationToken);
            return Ok(result);
        }

        [HttpGet("{id}")]
        [Authorize]
        public async Task<IActionResult> GetOrderById(int id, CancellationToken cancellationToken)
        {
            var result = await _sender.Send(new GetOrderByIdQuery(id), cancellationToken);

            if (!User.IsInRole("Admin"))
            {
                var currentUserIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(currentUserIdClaim, out var currentUserId) ||
                    !result.UserId.HasValue ||
                    result.UserId.Value != currentUserId)
                {
                    return Forbid();
                }
            }

            return Ok(result);
        }

        [HttpGet("metrics")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetOrdersMetrics(CancellationToken cancellationToken)
        {
            var result = await _sender.Send(new GetOrdersMetricsQuery(), cancellationToken);
            return Ok(result);
        }

        [HttpPost("checkout")]
        [AllowAnonymous]
        [EnableRateLimiting("checkout")]
        public async Task<IActionResult> Checkout([FromBody] CartDto cart, CancellationToken cancellationToken)
        {
            var result = await _sender.Send(new CheckoutOrderCommand(cart), cancellationToken);
            return Ok(result);
        }

        [HttpPost("webhook")]
        [AllowAnonymous]
        public async Task<IActionResult> MercadoPagoWebhook(
            [FromQuery(Name = "data.id")] string? dataIdQuery = null,
            [FromQuery] string? type = null,
            CancellationToken cancellationToken = default)
        {
            string? dataId = dataIdQuery;
            string? eventType = type;

            if (string.IsNullOrWhiteSpace(dataId) || string.IsNullOrWhiteSpace(eventType))
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: cancellationToken);
                    var root = doc.RootElement;

                    if (string.IsNullOrWhiteSpace(eventType) && root.TryGetProperty("type", out var typeProp))
                    {
                        eventType = typeProp.GetString();
                    }

                    if (string.IsNullOrWhiteSpace(dataId) &&
                        root.TryGetProperty("data", out var dataProp) &&
                        dataProp.TryGetProperty("id", out var idProp))
                    {
                        dataId = idProp.ValueKind == JsonValueKind.String ? idProp.GetString() : idProp.ToString();
                    }
                }
                catch (JsonException)
                {
                    // Payload no JSON o vacío; se continúa con query params disponibles.
                }
            }

            var signatureHeader = Request.Headers["x-signature"].FirstOrDefault();
            var requestIdHeader = Request.Headers["x-request-id"].FirstOrDefault();

            var result = await _sender.Send(
                new ProcessMercadoPagoWebhookCommand(signatureHeader, requestIdHeader, dataId, eventType),
                cancellationToken);

            if (!result.IsAuthorized)
            {
                return Unauthorized(new { message = result.Message });
            }

            return Ok(new { processed = result.Processed, message = result.Message });
        }

        [HttpPost("confirm-payment")]
        [AllowAnonymous]
        public async Task<IActionResult> ConfirmPayment([FromBody] ConfirmPaymentCommand command, CancellationToken cancellationToken)
        {
            var message = await _sender.Send(command, cancellationToken);
            return Ok(new { message });
        }

        [HttpGet("payment-return")]
        [AllowAnonymous]
        public async Task<IActionResult> PaymentReturn(
             [FromQuery] string? status,
             [FromQuery] string? preference_id,
             [FromQuery] string? external_reference,
             [FromQuery] string? payment_id = null,
             [FromQuery] string? collection_id = null,
             CancellationToken cancellationToken = default)
        {
            var effectivePaymentId = !string.IsNullOrWhiteSpace(payment_id) ? payment_id : collection_id;
            var redirectUrl = await _sender.Send(
                new ProcessPaymentReturnCommand(status, preference_id, external_reference, effectivePaymentId, Request.Host.Host),
                cancellationToken);

            return Redirect(redirectUrl);
        }
    }
}
