using System.Runtime.Serialization;
using Deepfake_analysis.Models;

namespace Deepfake_analysis.Soap
{
    /// <summary>
    /// Контракты данных SOAP-сервиса: в каком виде объекты уходят клиенту в XML.
    /// Это отдельные классы, а не модели из Models: формат обмена с внешними системами
    /// не должен меняться каждый раз, когда меняется внутреннее устройство программы.
    /// Перечисления (вердикт, статус, модель...) берутся из Models как есть: в WSDL они
    /// описаны списками допустимых значений.
    /// </summary>
    public static class SoapContract
    {
        /// <summary>
        /// Пространство имён XML всех сообщений сервиса. Это идентификатор, а не настоящий сайт;
        /// версия в конце — на случай несовместимых изменений формата.
        /// Записано в виде http-адреса: адрес вида urn:... SoapCore искажает при построении WSDL.
        /// </summary>
        public const string Namespace = "http://deepfake-analysis.local/soap/v1";
    }

    [DataContract(Namespace = SoapContract.Namespace)]
    public class LoginResult
    {
        /// <summary>JWT: передаётся в HTTP-заголовке Authorization: Bearer — так же, как в REST.</summary>
        [DataMember(Order = 1)] public string Token { get; set; } = string.Empty;
        [DataMember(Order = 2)] public DateTime ExpiresAt { get; set; }
        [DataMember(Order = 3)] public string Login { get; set; } = string.Empty;
        [DataMember(Order = 4)] public string Role { get; set; } = string.Empty;
    }

    [DataContract(Namespace = SoapContract.Namespace)]
    public class DetectorInfo
    {
        [DataMember(Order = 1)] public int Id { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; } = string.Empty;
        [DataMember(Order = 3)] public DetectorModel Model { get; set; }
        [DataMember(Order = 4)] public double Threshold { get; set; }
        [DataMember(Order = 5)] public bool IsActive { get; set; }
        [DataMember(Order = 6)] public bool HasHeatmap { get; set; }

        public static DetectorInfo From(Detector detector) => new()
        {
            Id = detector.Id,
            Name = detector.Name,
            Model = detector.Model,
            Threshold = detector.Threshold,
            IsActive = detector.IsActive,
            HasHeatmap = detector.HasHeatmap
        };
    }

    [DataContract(Namespace = SoapContract.Namespace)]
    public class ImageInfo
    {
        [DataMember(Order = 1)] public int Id { get; set; }
        [DataMember(Order = 2)] public string FileName { get; set; } = string.Empty;
        [DataMember(Order = 3)] public string ContentType { get; set; } = string.Empty;
        [DataMember(Order = 4)] public long SizeBytes { get; set; }
        [DataMember(Order = 5)] public int Width { get; set; }
        [DataMember(Order = 6)] public int Height { get; set; }
        [DataMember(Order = 7)] public DateTime UploadedAt { get; set; }

        public static ImageInfo From(ImageRecord image) => new()
        {
            Id = image.Id,
            FileName = image.FileName,
            ContentType = image.ContentType,
            SizeBytes = image.SizeBytes,
            Width = image.Width,
            Height = image.Height,
            UploadedAt = image.UploadedAt
        };
    }

    /// <summary>Анализ со всеми результатами. Пока Status = Queued или Running, поля результата пустые (xsi:nil).</summary>
    [DataContract(Namespace = SoapContract.Namespace)]
    public class AnalysisInfo
    {
        [DataMember(Order = 1)] public int Id { get; set; }
        [DataMember(Order = 2)] public int ImageId { get; set; }
        [DataMember(Order = 3)] public int DetectorId { get; set; }
        [DataMember(Order = 4)] public AnalysisStatus Status { get; set; }
        [DataMember(Order = 5)] public string? Error { get; set; }
        [DataMember(Order = 6)] public double? RealProbability { get; set; }
        [DataMember(Order = 7)] public double? GeneratedProbability { get; set; }
        [DataMember(Order = 8)] public Verdict? Verdict { get; set; }
        [DataMember(Order = 9)] public bool HasHeatmap { get; set; }
        [DataMember(Order = 10)] public double? Entropy { get; set; }
        [DataMember(Order = 11)] public double? Concentration { get; set; }
        [DataMember(Order = 12)] public double? StdDeviation { get; set; }
        [DataMember(Order = 13)] public ImageRegion? CriticalRegion { get; set; }
        [DataMember(Order = 14)] public AnomalyType? AnomalyType { get; set; }
        [DataMember(Order = 15)] public string? Conclusion { get; set; }
        [DataMember(Order = 16)] public DateTime CreatedAt { get; set; }
        [DataMember(Order = 17)] public DateTime? CompletedAt { get; set; }
        [DataMember(Order = 18)] public double? DurationSeconds { get; set; }

        public static AnalysisInfo From(AnalysisResult analysis, string detectorName) => new()
        {
            Id = analysis.Id,
            ImageId = analysis.ImageId,
            DetectorId = analysis.DetectorId,
            Status = analysis.Status,
            Error = analysis.Error,
            RealProbability = analysis.RealProbability,
            GeneratedProbability = analysis.GeneratedProbability,
            Verdict = analysis.Verdict,
            HasHeatmap = analysis.HasHeatmap,
            Entropy = analysis.Entropy,
            Concentration = analysis.Concentration,
            StdDeviation = analysis.StdDeviation,
            CriticalRegion = analysis.CriticalRegion,
            AnomalyType = analysis.AnomalyType,
            Conclusion = analysis.BuildConclusion(detectorName),
            CreatedAt = analysis.CreatedAt,
            CompletedAt = analysis.CompletedAt,
            DurationSeconds = analysis.DurationSeconds
        };
    }

    [DataContract(Namespace = SoapContract.Namespace)]
    public class DetectorStatisticsInfo
    {
        [DataMember(Order = 1)] public int DetectorId { get; set; }
        [DataMember(Order = 2)] public string DetectorName { get; set; } = string.Empty;
        [DataMember(Order = 3)] public DetectorModel Model { get; set; }
        [DataMember(Order = 4)] public bool IsActive { get; set; }
        [DataMember(Order = 5)] public double Threshold { get; set; }
        [DataMember(Order = 6)] public int AnalysesCount { get; set; }
        [DataMember(Order = 7)] public int GeneratedCount { get; set; }
        [DataMember(Order = 8)] public int RealCount { get; set; }
        [DataMember(Order = 9)] public double? AverageRealProbability { get; set; }
        [DataMember(Order = 10)] public double? AverageDurationSeconds { get; set; }
    }
}
