using System.Globalization;
using System.Linq.Expressions;
using Deepfake_analysis.Detection;

namespace Deepfake_analysis.Models
{
    /// <summary>
    /// Проверка одного изображения одним детектором.
    /// Жизненный цикл: Queued (в очереди) → Running (считается) → Completed или Failed.
    /// Пока анализ не завершён, вероятность, метрики и вердикт пустые (null).
    /// </summary>
    public class AnalysisResult
    {
        /// <summary>
        /// Срок, после которого выполняющийся анализ считается брошенным: копия сервера, которая его взяла,
        /// упала или была выключена. Обычный расчёт идёт 1–20 секунд, поэтому запас многократный.
        /// </summary>
        public static readonly TimeSpan AbandonedAfter = TimeSpan.FromMinutes(2);

        public int Id { get; set; }
        public int ImageId { get; private set; }
        public int DetectorId { get; private set; }

        public AnalysisStatus Status { get; private set; } = AnalysisStatus.Queued;

        /// <summary>Причина, если анализ завершился ошибкой.</summary>
        public string? Error { get; private set; }

        /// <summary>Вероятность того, что изображение настоящее (выход модели после сигмоиды).</summary>
        public double? RealProbability { get; private set; }

        // Метрики тепловой карты Integrated Gradients; у детектора без карты (CatBoost) остаются пустыми.
        public bool HasHeatmap { get; private set; }
        public double? Entropy { get; private set; }
        public double? Concentration { get; private set; }
        public double? StdDeviation { get; private set; }
        public ImageRegion? CriticalRegion { get; private set; }
        public AnomalyType? AnomalyType { get; private set; }

        public Verdict? Verdict { get; private set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? StartedAt { get; private set; }
        public DateTime? CompletedAt { get; private set; }

        public double? GeneratedProbability => RealProbability == null ? null : Math.Round(1 - RealProbability.Value, 4);

        /// <summary>Сколько секунд модель считала результат.</summary>
        public double? DurationSeconds => StartedAt == null || CompletedAt == null
            ? null
            : Math.Round((CompletedAt.Value - StartedAt.Value).TotalSeconds, 1);

        /// <summary>Новый анализ в очереди.</summary>
        public static AnalysisResult Queue(ImageRecord image, Detector detector) =>
            new() { ImageId = image.Id, DetectorId = detector.Id };

        /// <summary>
        /// Какие анализы можно взять в расчёт: ждущие в очереди и брошенные (выполняются дольше <see cref="AbandonedAfter"/>).
        /// Условие записано выражением, чтобы EF Core перевёл его в SQL: по нему обработчик и выбирает анализы,
        /// и атомарно забирает их себе (см. AnalysisWorker) — так две копии сервера не возьмут один анализ.
        /// </summary>
        public static Expression<Func<AnalysisResult, bool>> CanBeTaken(DateTime now)
        {
            var abandonedBefore = now - AbandonedAfter;
            return a => a.Status == AnalysisStatus.Queued ||
                        (a.Status == AnalysisStatus.Running && a.StartedAt < abandonedBefore);
        }

        /// <summary>Записывает ответ модели и выносит вердикт по порогу детектора.</summary>
        public void Complete(Detector detector, double realProbability, HeatmapAnalysis? heatmap)
        {
            EnsureRunning();

            RealProbability = realProbability;
            HasHeatmap = heatmap != null;
            Entropy = heatmap?.Entropy;
            Concentration = heatmap?.Concentration;
            StdDeviation = heatmap?.StdDeviation;
            CriticalRegion = heatmap?.CriticalRegion;
            AnomalyType = heatmap?.AnomalyType;

            Status = AnalysisStatus.Completed;
            CompletedAt = DateTime.UtcNow;
            Evaluate(detector);
        }

        public void Fail(string error)
        {
            EnsureRunning();

            Status = AnalysisStatus.Failed;
            Error = error;
            CompletedAt = DateTime.UtcNow;
        }

        /// <summary>Выносит вердикт заново — например, когда у детектора поменяли порог.</summary>
        public void Evaluate(Detector detector)
        {
            if (detector.Id != DetectorId)
                throw new ArgumentException("Анализ выполнен другим детектором.", nameof(detector));

            if (RealProbability != null)
                Verdict = detector.Classify(RealProbability.Value);
        }

        /// <summary>Текстовое обоснование вердикта; пока анализ не завершён — null.</summary>
        public string? BuildConclusion(string detectorName)
        {
            if (Status != AnalysisStatus.Completed)
                return null;

            var verdict = Verdict == Models.Verdict.Generated ? "сгенерированное" : "настоящее";
            var percent = (GeneratedProbability!.Value * 100).ToString("F2", CultureInfo.InvariantCulture);
            var text = $"Модель {detectorName} определила изображение как {verdict}, вероятность генерации {percent}%.";

            if (!HasHeatmap)
                return text + " Тепловая карта для этой модели не строится.";

            var region = CriticalRegion switch
            {
                ImageRegion.Top => "в верхней части",
                ImageRegion.Center => "в центральной части",
                ImageRegion.Bottom => "в нижней части",
                ImageRegion.Left => "слева",
                _ => "справа"
            };

            var anomaly = AnomalyType == Models.AnomalyType.GeometryAndContours
                ? "нарушение геометрии и контуров"
                : "неестественная текстура и шум";

            return $"{text} Критическая зона активации обнаружена {region}. " +
                   $"Природа аномалий квалифицирована как: {anomaly}.";
        }

        private void EnsureRunning()
        {
            if (Status != AnalysisStatus.Running)
                throw new InvalidOperationException($"Анализ не выполняется, его состояние: {Status}.");
        }
    }

    /// <summary>Картинки тепловой карты (PNG). Отдельная таблица, чтобы списки анализов не тянули из базы мегабайты.</summary>
    public class AnalysisHeatmap
    {
        public int AnalysisId { get; set; }
        public byte[] HeatmapPng { get; set; } = [];
        public byte[] OverlayPng { get; set; } = [];
    }
}
