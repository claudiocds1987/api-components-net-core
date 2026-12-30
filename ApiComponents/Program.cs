using ApiComponents.Infrastructure;
using ApiComponents.Infrastructure.Seed;
using ApiComponents.Services;
using ApiComponents.Infrastructure.Context;
using ApiComponents.GraphQL;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using ApiComponents.Application.Interfaces;
using ApiComponents.Infrastructure.Services;
using ApiComponents.Application.Mappings;
using ApiComponents.Application.Features.Products.Commands;

var builder = WebApplication.CreateBuilder(args);

// --- 1. PARCHE DE SEGURIDAD PARA HOSTING (TLS) ---
// Obligatorio para que MonsterASP pueda hablar con los servidores de Mercado Pago
ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;

// --- 2. CONFIGURACIÓN DE CORS DESDE AllowedOrigins ---
var allowedOriginsConfig = builder.Configuration["AllowedOrigins"];
var allowedOrigins = builder.Configuration.GetSection("AllowedOrigins").Get<string[]>();
if (allowedOrigins is null || allowedOrigins.Length == 0)
{
    allowedOrigins = string.IsNullOrWhiteSpace(allowedOriginsConfig)
        ? Array.Empty<string>()
        : allowedOriginsConfig
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(origin => origin.TrimEnd('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
    });
});

// --- 2b. RATE LIMITING ---
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("gemini", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("checkout", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// --- 3. CONFIGURACIÓN DE JSON ---
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        // 1. Evita el error de ciclos infinitos al serializar relaciones
        options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;

        // 2. CAMBIO CLAVE: Forzamos CamelCase (minúsculas) para que coincida con Angular
        // Esto convertirá Items -> items, TotalItems -> totalItems automáticamente.
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

// --- 4. CONFIGURACIÓN DE BASE DE DATOS Y REPOSITORIOS ---
// Al pasarle 'builder.Configuration', el método tiene acceso al connection string
builder.Services.AddInfrastructure(builder.Configuration);

// --- 5. INYECCIÓN DE DEPENDENCIAS REPOSITORIOS ---

// IR BOORANDO LOS SERVICIOS DESDE EMPLOYEESERVICE HASTA PRODUCTEXTRAATTRIBUTESERVICE A MEDIDA QUE SE VAN HACIENDO LSO COMMADN Y QUERIES MEDIATOR MENO FILESERVICE Y AUTOMMAPER
builder.Services.AddScoped<ICountryService, CountryService>();
//builder.Services.AddScoped<IBrandService, BrandService>();
//builder.Services.AddScoped<IProductReviewService, ProductReviewService>();
builder.Services.AddScoped<IProductExtraAttributeService, ProductExtraAttributeService>();
// Servicio para procesar imágenes/archivos (necesario para repositorios que lo inyectan)
builder.Services.AddScoped<IFileService, FileService>();
// Registro actualizado para AutoMapper
builder.Services.AddAutoMapper(cfg =>
{
    // Localiza el ensamblado de MappingProfile y registra todos los perfiles allí
    cfg.AddMaps(typeof(MappingProductExtraAttributesProfile).Assembly);
});

// --- Mediator ---
// Lo que hace es decirle a MediatR: "Ve a buscar a la asamblea (Assembly) donde vive la clase CreateProductCommandHandler, escanea todos los archivos de ese proyecto, y registra
// automáticamente todos los Handlers que encuentres".
// Como todos mis Handlers (de Products, de Auth, de Employees, etc.) viven dentro del mismo proyecto/ensamblado (ApiComponents.Application),
// con darle a MediatR una sola clase de referencia (ApiComponents.Application.Features.Products.Commands.CreateProduct.CreateProductCommandHandler) de este proyecto,
// es suficiente para que encuentre y registre mágicamente al resto. No es necesario agregarlos uno por uno.
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(CreateProductCommandHandler).Assembly));

// --- CONFIGURACIÓN DE GRAPHQL (HotChocolate) ---
// Esto habilita el motor de consultas dinámicas sin afectar a los controladores REST.
// HotChocolate v15 inyectará el DbContext automáticamente porque ya está registrado en builder.Services.
builder.Services
    .AddHttpClient()
    .AddGraphQLServer()
    .AddQueryType<Query>()           // Registra la clase donde definimos las consultas
    .AddProjections()                // Permite que el SQL solo traiga las columnas pedidas desde el Front
    .AddFiltering()                  // Habilita filtros avanzados (where)
    .AddSorting()                   // Habilita ordenamiento dinámico (orderby)
    .ModifyCostOptions(o => o.MaxFieldCost = 10000);

// --- 6. CONFIGURAR JWT ---
var jwtKey = builder.Configuration["Jwt:Key"];
// Validación de seguridad para evitar el crash 500.30 o claves débiles en configuración
if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException("Jwt:Key no está configurada o tiene menos de 32 bytes (256 bits).");
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });

// --- 7. SWAGGER ---
// Swagger siempre disponible para pruebas directas
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ApiComponents API",
        Version = "v1",
        Description = "API de Componentes - .NET 8"
    });

    // CONFIGURACIÓN PARA JWT EN SWAGGER
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        // Al usar SecuritySchemeType.Http y Scheme = "bearer", 
        // Swagger añade automáticamente la palabra "Bearer "
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Pegue directamente su token JWT aquí."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
});

// Registra el servicio en segundo plano (Background Service) que se ejecuta automáticamente 
// mientras la API está encendida. Su trabajo es correr periódicamente (por ejemplo, cada 5 minutos) 
// para invocar al comando que limpia y cancela las órdenes vencidas, liberando el stock 
// de las compras que los usuarios abandonaron.
builder.Services.AddHostedService<ApiComponents.Services.ExpiredOrdersCleanupService>();

var app = builder.Build();

// --- Manejo Global de Excepciones ---
app.UseMiddleware<ApiComponents.Middlewares.GlobalExceptionMiddleware>();

// --- 8. MIDDLEWARES (Orden Crítico) ---
// UseCors: Permite (o deniega) que aplicaciones desde otros dominios (como mi app de Angular) consuman la API.
app.UseCors("AllowAngular");
// app.UseStaticFiles(): Permite leer la carpeta en donde estan las imagenes wwwroot/uploads
app.UseStaticFiles();
// UseSwagger(); genera el archivo JSON con la definición. 
app.UseSwagger();
// UseSwaggerUI monta la interfaz gráfica para probar los endpoints.
app.UseSwaggerUI(c =>
{
    // Usamos "./swagger/v1/swagger.json" para forzar que busque en la carpeta actual
    c.SwaggerEndpoint("./swagger/v1/swagger.json", "ApiComponents v1");
    c.RoutePrefix = string.Empty;
});
// UseHttpsRedirection: Fuerza a que cualquier petición HTTP se pase a HTTPS
app.UseHttpsRedirection();
// UseRouting: Este es el "GPS". Analiza la URL y decide a qué controlador pertenece la petición. Antes de CORS y de la Autorización para que el sistema sepa qué reglas aplicar a esa ruta específica.
app.UseRouting();
// UseRateLimiter: Limita peticiones por IP en endpoints sensibles (/api/gemini/*, /api/orders/checkout)
app.UseRateLimiter();
// UseAuthentication: "¿Quién eres?". Verifica si traes un token válido o una cookie.
app.UseAuthentication();
// UseAuthorization: "¿Tienes permiso?".Una vez que sabemos quién eres, este middleware revisa si tu rol te permite entrar a ese endpoint.
app.UseAuthorization();
// MapControllers: Es el final del camino. Ejecuta la lógica de tu controlador.
app.MapControllers();
// MapGraphQL: Habilita el endpoint único para GraphQL (/graphql)
app.MapGraphQL("/graphql");

// --- 9. MIGRACIONES Y SEED DATA ---
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var context = services.GetRequiredService<AppDbContext>();
    try
    {
        // --- APLICAR MIGRACIONES PENDIENTES ---
        // Esto iguala la estructura de MonsterASP con mi base local automáticamente
        if (context.Database.GetPendingMigrations().Any())
        {
            context.Database.Migrate();
            Console.WriteLine("Migraciones aplicadas con éxito.");
        }

        // --- CARGAR DATOS INICIALES ---
        // Ejecuta el Seeding de datos maestros (Categorías, Marcas, etc.).
        // El método es idempotente: solo insertará registros si las tablas están vacías (Esto esta configurado en DbSeeders),
        // evitando duplicados en cada reinicio de la aplicación.
        await DbSeeder.SeedAll(context);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error en el proceso de inicio (Migración/Seed): {ex.Message}");
    }
}

app.Run();

public partial class Program { }
