using ApiComponents.Application.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ApiComponents.Infrastructure.Services;

public class PaymentsOptionsValidator : IValidateOptions<PaymentsOptions>
{
    private readonly IHostEnvironment _environment;

    public PaymentsOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, PaymentsOptions options)
    {
        var failures = new List<string>();
        var normalizedMode = PaymentsOptions.NormalizeMode(options.Mode);

        if (!PaymentModes.All.Contains(normalizedMode, StringComparer.Ordinal))
        {
            failures.Add($"Payments:Mode '{options.Mode}' no es válido. Valores permitidos: {string.Join(", ", PaymentModes.All)}.");
        }

        if (options.MaxOrderAmount <= 0)
            failures.Add("Payments:MaxOrderAmount debe ser mayor a 0.");

        if (options.MaxItemQuantity <= 0)
            failures.Add("Payments:MaxItemQuantity debe ser mayor a 0.");

        if (options.MaxItemsPerOrder <= 0)
            failures.Add("Payments:MaxItemsPerOrder debe ser mayor a 0.");

        if (string.IsNullOrWhiteSpace(options.CurrencyId))
            failures.Add("Payments:CurrencyId no puede estar vacío.");

        if (normalizedMode == PaymentModes.Sandbox &&
            string.IsNullOrWhiteSpace(options.AccessToken) &&
            !options.FallbackToSimulatedWhenNoToken)
        {
            failures.Add("Payments:Mode es 'Sandbox' y FallbackToSimulatedWhenNoToken es false, pero falta AccessToken.");
        }

        if (normalizedMode == PaymentModes.Live)
        {
            if (!options.AllowLivePayments)
                failures.Add("Payments:Mode 'Live' está bloqueado. Debe habilitarse explícitamente Payments:AllowLivePayments=true.");

            if (!_environment.IsProduction())
                failures.Add($"Payments:Mode 'Live' solo está permitido en entorno Production (entorno actual: {_environment.EnvironmentName}).");

            if (string.IsNullOrWhiteSpace(options.AccessToken))
                failures.Add("Payments:Mode 'Live' requiere AccessToken configurado.");

            if (string.IsNullOrWhiteSpace(options.WebhookSecret))
                failures.Add("Payments:Mode 'Live' requiere Payments:WebhookSecret configurado.");

            if (string.IsNullOrWhiteSpace(options.PublicBaseUrl) ||
                !options.PublicBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                options.PublicBaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase))
            {
                failures.Add("Payments:Mode 'Live' requiere Payments:PublicBaseUrl con HTTPS y sin localhost.");
            }
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
