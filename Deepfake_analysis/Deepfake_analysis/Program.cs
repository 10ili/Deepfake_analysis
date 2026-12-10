using System.Security.Claims;
using System.ServiceModel.Channels;
using System.Text;
using System.Text.Json.Serialization;
using Deepfake_analysis.Auth;
using Deepfake_analysis.Background;
using Deepfake_analysis.Data;
using Deepfake_analysis.Detection;
using Deepfake_analysis.Services;
using Deepfake_analysis.Soap;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SoapCore;

// Корень приложения — папка, где ищутся appsettings.json, модели (models/) и база deepfake.db.
// При разработке (Visual Studio, dotnet run) это папка проекта. Релизный exe берёт свою собственную папку,
// поэтому его можно запускать откуда угодно — в том числе из консоли, открытой в другой папке.
var isDevelopment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == Environments.Development;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = isDevelopment ? null : AppContext.BaseDirectory,
});

// Секреты Docker Swarm: каждый секрет — файл в /run/secrets, имя файла — ключ настройки
// (например, Jwt__Key заменяет Jwt:Key из appsettings.json). Вне Docker папки нет, и строка ничего не делает.
builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);

// Add services to the container.

var jwtSection = builder.Configuration.GetSection("Jwt");
var jwt = jwtSection.Get<JwtOptions>() ?? new JwtOptions();

builder.Services.Configure<JwtOptions>(jwtSection);
builder.Services.AddSingleton<TokenService>();

// База данных: файл SQLite. Относительный путь считается от корня приложения (см. выше).
var connection = new SqliteConnectionStringBuilder(builder.Configuration.GetConnectionString("Default"));
connection.DataSource = Path.GetFullPath(connection.DataSource, builder.Environment.ContentRootPath);
builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection.ToString()));

// Сервисы — вся работа с данными; контроллеры обращаются только к ним.
// Scoped: свой экземпляр на каждый HTTP-запрос, как и у AppDbContext.
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IImageService, ImageService>();
builder.Services.AddScoped<IDetectorService, DetectorService>();
builder.Services.AddScoped<IAnalysisService, AnalysisService>();
builder.Services.AddScoped<IReportService, ReportService>();

// Модели и фоновый расчёт: по одному экземпляру на всё приложение.
builder.Services.Configure<ModelOptions>(builder.Configuration.GetSection("Models"));
builder.Services.AddSingleton<ModelRegistry>();
builder.Services.AddSingleton<AnalysisSignal>();
builder.Services.AddHostedService<AnalysisWorker>();

// Проверка готовности для оркестратора: GET /health отвечает 200, если файлы моделей на месте, иначе 503.
builder.Services.AddHealthChecks().AddCheck<ModelFilesHealthCheck>("models");

// SOAP-сервис: второй интерфейс к тем же сервисам. HttpContextAccessor нужен ему, чтобы проверить токен вызывающего.
builder.Services.AddSoapCore();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IDeepfakeSoapService, DeepfakeSoapService>();

// Ошибки сервисов (404, 400, 409, 503) превращаются в ответы в формате ProblemDetails.
builder.Services.AddExceptionHandler<ServiceExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy => policy
        .WithOrigins("http://localhost:4200")
        .AllowAnyHeader()
        .AllowAnyMethod());
});

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// При первом запуске создаёт файл базы с таблицами и заполняет начальными данными.
using (var scope = app.Services.CreateScope())
{
    await DbInitializer.InitializeAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), connection.DataSource + "-lock");
}

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// HTTPS-редиректа нет намеренно: клиенты API при перенаправлении на другой порт
// отбрасывают заголовок Authorization, и запрос с токеном получает 401.
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();

// SOAP 1.1 (как BasicHttpBinding в WCF): POST-запросы с XML-конвертом на /soap/analysis, описание — /soap/analysis?wsdl.
// Регистрируется как маршрут (как MapControllers), поэтому токен из заголовка Authorization к этому моменту уже прочитан.
// Приведение к IEndpointRouteBuilder выбирает вариант «маршрут» из двух одноимённых методов SoapCore.
((IEndpointRouteBuilder)app).UseSoapEndpoint<IDeepfakeSoapService>("/soap/analysis",
    new SoapEncoderOptions { MessageVersion = MessageVersion.Soap11 },
    SoapSerializer.DataContractSerializer);

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
