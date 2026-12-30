namespace ApiComponents.Application.Options;

public static class PaymentModes
{
    public const string Disabled = "Disabled";
    public const string Simulated = "Simulated";
    public const string Sandbox = "Sandbox";
    public const string Live = "Live";

    public static readonly string[] All = [Disabled, Simulated, Sandbox, Live];
}

public class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>
    /// Modo de pasarela: Disabled | Simulated | Sandbox | Live.
    /// Por defecto Simulated (seguro para portafolio público).
    /// </summary>
    public string Mode { get; set; } = PaymentModes.Simulated;

    /// <summary>
    /// Seguro explícito adicional requerido para permitir cobros reales en producción.
    /// </summary>
    public bool AllowLivePayments { get; set; } = false;

    /// <summary>
    /// Si es true y Mode es Sandbox pero falta AccessToken, hace fallback seguro a Simulated.
    /// </summary>
    public bool FallbackToSimulatedWhenNoToken { get; set; } = true;

    /// <summary>
    /// Si es true (default), en modo Simulated también se descuenta stock al comprar
    /// y se restaura si la orden es rechazada, cancelada o expira.
    /// </summary>
    public bool ReserveStockInDemo { get; set; } = true;

    public decimal MaxOrderAmount { get; set; } = 500000m;
    public int MaxItemQuantity { get; set; } = 10;
    public int MaxItemsPerOrder { get; set; } = 20;
    public string CurrencyId { get; set; } = "ARS";

    public string PublicBaseUrl { get; set; } = string.Empty;
    public string FrontendBaseUrl { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string WebhookSecret { get; set; } = string.Empty;

    public string BannerMessage { get; set; } =
        "Entorno de demostración: no se realizan cobros reales ni envíos.";

    public string ResolveEffectiveMode()
    {
        var normalized = NormalizeMode(Mode);

        if (normalized == PaymentModes.Sandbox &&
            string.IsNullOrWhiteSpace(AccessToken) &&
            FallbackToSimulatedWhenNoToken)
        {
            return PaymentModes.Simulated;
        }

        return normalized;
    }

    public bool IsDemoMode()
    {
        var effective = ResolveEffectiveMode();
        return effective is PaymentModes.Simulated or PaymentModes.Sandbox or PaymentModes.Disabled;
    }

    public bool ShouldShowTestBanner()
    {
        return ResolveEffectiveMode() != PaymentModes.Live;
    }

    public static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
            return PaymentModes.Simulated;

        return mode.Trim().ToLowerInvariant() switch
        {
            "disabled" => PaymentModes.Disabled,
            "simulated" => PaymentModes.Simulated,
            "sandbox" => PaymentModes.Sandbox,
            "live" => PaymentModes.Live,
            _ => mode.Trim()
        };
    }
}
