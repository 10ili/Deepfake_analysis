using Deepfake_analysis.Data;
using Deepfake_analysis.Detection;
using Deepfake_analysis.Models;
using Microsoft.EntityFrameworkCore;

namespace Deepfake_analysis.Background
{
    /// <summary>
    /// Фоновая служба: работает всё время, пока запущен сервер, берёт анализы из очереди и прогоняет
    /// картинку через модель. Анализы считаются строго по одному — нейросеть и так занимает весь процессор.
    /// <para>
    /// Очередь — таблица анализов в общей базе. Копий сервера может быть несколько (Docker Swarm), и каждая
    /// забирает анализы сама — шаблон «конкурирующие потребители»: кто первым взял анализ, тот его и считает.
    /// </para>
    /// </summary>
    public sealed class AnalysisWorker(
        AnalysisSignal signal,
        IServiceScopeFactory scopeFactory,
        ModelRegistry models,
        ILogger<AnalysisWorker> logger) : BackgroundService
    {
        /// <summary>
        /// Как часто заглядывать в базу без сигнала. Сигнал приходит только от своей копии сервера,
        /// а анализы, принятые другой копией, этот обработчик находит при такой проверке.
        /// </summary>
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                int? analysisId = null;
                try
                {
                    analysisId = await TakeNextAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Не удалось прочитать очередь анализов");
                }

                if (analysisId == null)
                {
                    await signal.WaitAsync(PollInterval, stoppingToken);
                    continue;
                }

                try
                {
                    await ProcessAsync(analysisId.Value);
                }
                catch (Exception ex)
                {
                    // Ошибка одного анализа не должна останавливать всю очередь.
                    logger.LogError(ex, "Не удалось обработать анализ {AnalysisId}", analysisId);
                }
            }
        }

        /// <summary>
        /// Забирает себе следующий анализ: ждущий в очереди или брошенный упавшей копией сервера.
        /// Возвращает его номер или null, если работы нет.
        /// </summary>
        private async Task<int?> TakeNextAsync(CancellationToken cancellationToken)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            var candidates = await db.Analyses
                .Where(AnalysisResult.CanBeTaken(now))
                .OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.Status })
                .Take(10)
                .ToListAsync(cancellationToken);

            foreach (var candidate in candidates)
            {
                // Захват одной командой SQL: UPDATE ... SET Status = 'Running' WHERE Id = ... AND <анализ ещё можно взять>.
                // База выполняет такие команды по одной, поэтому если другая копия успела раньше,
                // условие уже ложно и обновится 0 строк — анализ достанется только одной копии.
                var taken = await db.Analyses
                    .Where(a => a.Id == candidate.Id)
                    .Where(AnalysisResult.CanBeTaken(now))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(a => a.Status, AnalysisStatus.Running)
                        .SetProperty(a => a.StartedAt, (DateTime?)now), cancellationToken);

                if (taken == 1)
                {
                    if (candidate.Status == AnalysisStatus.Running)
                        logger.LogWarning("Анализ {AnalysisId} был брошен другой копией сервера — расчёт начат заново", candidate.Id);
                    else
                        logger.LogInformation("Анализ {AnalysisId} взят в расчёт", candidate.Id);
                    return candidate.Id;
                }
            }

            return null;
        }

        private async Task ProcessAsync(int analysisId)
        {
            // DbContext живёт недолго (на один запрос), поэтому для каждого анализа создаём свой.
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var analysis = await db.Analyses.FindAsync(analysisId);
            if (analysis == null)
                return;   // анализ успели удалить

            var detector = await db.Detectors.FindAsync(analysis.DetectorId);
            var content = await db.ImageFiles
                .Where(f => f.ImageId == analysis.ImageId)
                .Select(f => f.Content)
                .FirstOrDefaultAsync();

            try
            {
                if (detector == null || content == null)
                    throw new InvalidOperationException("Не найдены детектор или файл изображения.");

                // Расчёт занимает до ~15 секунд процессорного времени — выносим его в отдельный поток.
                var result = await Task.Run(() =>
                {
                    using var rgb = ImageLoader.Decode(content);
                    return models.Get(detector.Model).Analyze(rgb);
                });

                analysis.Complete(detector, result.RealProbability, result.Heatmap);
                if (result.Heatmap != null)
                {
                    db.Heatmaps.Add(new AnalysisHeatmap
                    {
                        AnalysisId = analysis.Id,
                        HeatmapPng = result.Heatmap.HeatmapPng,
                        OverlayPng = result.Heatmap.OverlayPng,
                    });
                }
                logger.LogInformation("Анализ {AnalysisId} готов за {Seconds} с: P(real) = {Probability:F4}",
                    analysis.Id, analysis.DurationSeconds, result.RealProbability);
            }
            catch (Exception ex)
            {
                analysis.Fail(ex.Message);
                logger.LogWarning(ex, "Анализ {AnalysisId} завершился ошибкой", analysis.Id);
            }

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Время начала расчёта — метка версии (см. AppDbContext): если она в базе уже другая,
                // анализ удалили или его, сочтя брошенным, забрала другая копия. Результат этой копии отбрасывается.
                logger.LogInformation("Анализ {AnalysisId} удалён или пересчитывается другой копией сервера, результат отброшен", analysis.Id);
            }
            catch (DbUpdateException)
            {
                // Картинку удалили, пока шёл расчёт, — сохранять результат некуда.
                logger.LogInformation("Анализ {AnalysisId} удалён во время расчёта, результат отброшен", analysis.Id);
            }
        }
    }
}
