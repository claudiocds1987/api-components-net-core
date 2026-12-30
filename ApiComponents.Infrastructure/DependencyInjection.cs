using ApiComponents.Application.Interfaces;
using ApiComponents.Application.Options;
using ApiComponents.Application.Repositories;
using ApiComponents.Infrastructure.Context;
using ApiComponents.Infrastructure.Repositories;
using ApiComponents.Infrastructure.Services;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ApiComponents.Infrastructure
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
        {
            var connectionString = configuration.GetConnectionString("Connection");

            // Validación de seguridad
            if (string.IsNullOrEmpty(connectionString))
            {
                throw new InvalidOperationException("La cadena de conexión 'Connection' no está configurada.");
            }
            // 1.Configura la conexión a la base de datos(SQL Server) y activa reintentos automáticos ante fallos de red
            services.AddDbContext<AppDbContext>(options =>
                options.UseSqlServer(connectionString, sqlOptions =>
                {
                    sqlOptions.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null);
                    sqlOptions.UseCompatibilityLevel(120);
                }));

            // 2. Le dice a .NET: "Cuando alguien pida una interfaz de repositorio, 
            // entrégale su clase real correspondiente".
            services.AddScoped<IProductRepository, ProductRepository>();
            services.AddScoped<IEmployeeRepository, EmployeeRepository>();
            services.AddScoped<ICountryRepository, CountryRepository>();
            services.AddScoped<IOrderRepository, OrderRepository>();
            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<IGeminiRepository, GeminiRepository>();
            services.AddScoped<ICategoryRepository, CategoryRepository>();
            services.AddScoped<IBrandRepository, BrandRepository>();
            services.AddScoped<IProductReviewRepository, ProductReviewRepository>();
            services.AddScoped<IProductAttributeRepository, ProductAttributeRepository>();

            // 3. Configuración tipada y validada de pagos (Mercado Pago Sandbox / Simulated / Live bloqueado por defecto)
            services.AddSingleton<IValidateOptions<PaymentsOptions>, PaymentsOptionsValidator>();
            services.AddOptions<PaymentsOptions>()
                .Configure(options =>
                {
                    var section = configuration.GetSection(PaymentsOptions.SectionName);
                    if (section.Exists())
                    {
                        options.Mode = section[nameof(PaymentsOptions.Mode)] ?? options.Mode;
                        if (bool.TryParse(section[nameof(PaymentsOptions.AllowLivePayments)], out var allowLive))
                            options.AllowLivePayments = allowLive;
                        if (bool.TryParse(section[nameof(PaymentsOptions.FallbackToSimulatedWhenNoToken)], out var fallback))
                            options.FallbackToSimulatedWhenNoToken = fallback;
                        if (bool.TryParse(section[nameof(PaymentsOptions.ReserveStockInDemo)], out var reserveStock))
                            options.ReserveStockInDemo = reserveStock;
                        if (decimal.TryParse(section[nameof(PaymentsOptions.MaxOrderAmount)], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var maxOrderAmount))
                            options.MaxOrderAmount = maxOrderAmount;
                        if (int.TryParse(section[nameof(PaymentsOptions.MaxItemQuantity)], out var maxItemQuantity))
                            options.MaxItemQuantity = maxItemQuantity;
                        if (int.TryParse(section[nameof(PaymentsOptions.MaxItemsPerOrder)], out var maxItemsPerOrder))
                            options.MaxItemsPerOrder = maxItemsPerOrder;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.CurrencyId)]))
                            options.CurrencyId = section[nameof(PaymentsOptions.CurrencyId)]!;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.PublicBaseUrl)]))
                            options.PublicBaseUrl = section[nameof(PaymentsOptions.PublicBaseUrl)]!;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.FrontendBaseUrl)]))
                            options.FrontendBaseUrl = section[nameof(PaymentsOptions.FrontendBaseUrl)]!;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.AccessToken)]))
                            options.AccessToken = section[nameof(PaymentsOptions.AccessToken)]!;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.WebhookSecret)]))
                            options.WebhookSecret = section[nameof(PaymentsOptions.WebhookSecret)]!;
                        if (!string.IsNullOrWhiteSpace(section[nameof(PaymentsOptions.BannerMessage)]))
                            options.BannerMessage = section[nameof(PaymentsOptions.BannerMessage)]!;
                    }

                    options.Mode = PaymentsOptions.NormalizeMode(options.Mode);

                    if (string.IsNullOrWhiteSpace(options.AccessToken))
                    {
                        options.AccessToken = configuration["MercadoPago:AccessToken"] ?? string.Empty;
                    }

                    if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
                    {
                        options.PublicBaseUrl = configuration["MercadoPago:BaseUrl"] ?? string.Empty;
                    }
                })
                .ValidateOnStart();

            services.AddScoped<SimulatedPaymentGateway>();
            services.AddScoped<MercadoPagoGateway>();
            services.AddScoped<IPaymentGateway>(sp =>
            {
                var options = sp.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                var effectiveMode = options.ResolveEffectiveMode();
                return effectiveMode is PaymentModes.Sandbox or PaymentModes.Live
                    ? sp.GetRequiredService<MercadoPagoGateway>()
                    : sp.GetRequiredService<SimulatedPaymentGateway>();
            });

            return services;
        }
    }
}
