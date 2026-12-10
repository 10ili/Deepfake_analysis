using Deepfake_analysis.Models;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Deepfake_analysis.Detection
{
    /// <summary>
    /// Проверка готовности для /health: сервер считается рабочим, только если на месте файлы всех моделей.
    /// Оркестратор (Docker Swarm) опрашивает этот адрес и перезапускает контейнер, который перестал отвечать.
    /// </summary>
    public class ModelFilesHealthCheck(ModelRegistry models) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            var missing = Enum.GetValues<DetectorModel>()
                .Select(models.FindMissingFile)
                .OfType<string>()
                .Distinct()
                .ToList();

            return Task.FromResult(missing.Count == 0
                ? HealthCheckResult.Healthy("Файлы всех моделей на месте.")
                : HealthCheckResult.Unhealthy("Нет файлов моделей: " + string.Join(", ", missing)));
        }
    }
}
