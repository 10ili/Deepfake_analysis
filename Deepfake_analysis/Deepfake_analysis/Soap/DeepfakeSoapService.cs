using System.ServiceModel;
using Deepfake_analysis.Auth;
using Deepfake_analysis.Dtos;
using Deepfake_analysis.Models;
using Deepfake_analysis.Services;

namespace Deepfake_analysis.Soap
{
    /// <summary>
    /// SOAP-интерфейс системы: операции, которые описаны в WSDL (адрес /soap/analysis?wsdl).
    /// Внешняя система по WSDL сама получает список операций и формат сообщений.
    /// </summary>
    [ServiceContract(Namespace = SoapContract.Namespace, Name = "DeepfakeAnalysisService")]
    public interface IDeepfakeSoapService
    {
        /// <summary>Вход: проверяет логин и пароль и выдаёт JWT.</summary>
        [OperationContract]
        Task<LoginResult> Login(string login, string password);

        /// <summary>Детекторы; activeOnly = true — только включённые.</summary>
        [OperationContract]
        Task<DetectorInfo[]> GetDetectors(bool activeOnly);

        /// <summary>Загрузка изображения (только администратор). Файл передаётся в XML как base64.</summary>
        [OperationContract]
        Task<ImageInfo> UploadImage(string fileName, byte[] content);

        /// <summary>Запуск анализа (только администратор). Расчёт идёт в фоне, ответ приходит сразу со статусом Queued.</summary>
        [OperationContract]
        Task<AnalysisInfo> StartAnalysis(int imageId, int detectorId);

        /// <summary>Анализ по номеру: статус, вероятность, вердикт, метрики и заключение.</summary>
        [OperationContract]
        Task<AnalysisInfo> GetAnalysis(int analysisId);

        /// <summary>Тепловая карта PNG в base64; overlay = true — карта поверх изображения.</summary>
        [OperationContract]
        Task<byte[]> GetHeatmap(int analysisId, bool overlay);

        /// <summary>Сводный отчёт по детекторам (только для вошедших пользователей).</summary>
        [OperationContract]
        Task<DetectorStatisticsInfo[]> GetDetectorStatistics();
    }

    /// <summary>
    /// Реализация SOAP-операций. Своей логики здесь нет: каждая операция вызывает те же сервисы,
    /// что и REST-контроллеры, и переводит результат в контракты SOAP. Поэтому оба интерфейса
    /// всегда работают с одними данными и по одним правилам.
    /// </summary>
    public class DeepfakeSoapService(
        IHttpContextAccessor httpContext,
        IUserService users,
        TokenService tokens,
        IImageService images,
        IDetectorService detectors,
        IAnalysisService analyses,
        IReportService reports) : IDeepfakeSoapService
    {
        public Task<LoginResult> Login(string login, string password) => Run(async () =>
        {
            var user = await users.AuthenticateAsync(login ?? string.Empty, password ?? string.Empty)
                       ?? throw Fault("Client.Unauthorized", "Неверный логин или пароль.");

            var expires = tokens.GetExpiration();
            return new LoginResult
            {
                Token = tokens.CreateToken(user, expires),
                ExpiresAt = expires,
                Login = user.Login,
                Role = user.Role
            };
        });

        public Task<DetectorInfo[]> GetDetectors(bool activeOnly) => Run(async () =>
        {
            var list = await detectors.GetAllAsync(activeOnly ? true : null);
            return list.Select(DetectorInfo.From).ToArray();
        });

        public Task<ImageInfo> UploadImage(string fileName, byte[] content) => Run(async () =>
        {
            RequireRole(Roles.Admin);

            if (string.IsNullOrWhiteSpace(fileName))
                throw new BadRequestException("Не указано имя файла.");
            if (content == null || content.Length == 0)
                throw new BadRequestException("Файл пустой.");

            using var stream = new MemoryStream(content);
            return ImageInfo.From(await images.UploadAsync(fileName, content.Length, stream));
        });

        public Task<AnalysisInfo> StartAnalysis(int imageId, int detectorId) => Run(async () =>
        {
            RequireRole(Roles.Admin);

            var analysis = await analyses.QueueAsync(imageId, detectorId);
            return await ToInfo(analysis);
        });

        public Task<AnalysisInfo> GetAnalysis(int analysisId) => Run(async () =>
            await ToInfo(await analyses.GetAsync(analysisId)));

        public Task<byte[]> GetHeatmap(int analysisId, bool overlay) => Run(() =>
            analyses.GetHeatmapAsync(analysisId, overlay));

        public Task<DetectorStatisticsInfo[]> GetDetectorStatistics() => Run(async () =>
        {
            RequireRole();

            var statistics = await reports.GetDetectorStatisticsAsync();
            return statistics.Select(ToInfo).ToArray();
        });

        private async Task<AnalysisInfo> ToInfo(AnalysisResult analysis)
        {
            var detector = await detectors.GetAsync(analysis.DetectorId);
            return AnalysisInfo.From(analysis, detector.Name);
        }

        private static DetectorStatisticsInfo ToInfo(DetectorStatistics s) => new()
        {
            DetectorId = s.DetectorId,
            DetectorName = s.DetectorName,
            Model = s.Model,
            IsActive = s.IsActive,
            Threshold = s.Threshold,
            AnalysesCount = s.AnalysesCount,
            GeneratedCount = s.GeneratedCount,
            RealCount = s.RealCount,
            AverageRealProbability = s.AverageRealProbability,
            AverageDurationSeconds = s.AverageDurationSeconds
        };

        /// <summary>
        /// Проверка доступа. Токен читает тот же механизм JWT, что и для REST (app.UseAuthentication):
        /// без роли — достаточно войти, с ролью — нужна именно она.
        /// </summary>
        private void RequireRole(string? role = null)
        {
            var user = httpContext.HttpContext?.User;

            if (user?.Identity?.IsAuthenticated != true)
                throw Fault("Client.Unauthorized", "Нужен вход: передайте токен из операции Login в заголовке Authorization: Bearer <токен>.");

            if (role != null && !user.IsInRole(role))
                throw Fault("Client.Forbidden", "Операция доступна только администратору.");
        }

        /// <summary>
        /// Выполняет операцию и переводит ошибки сервисов (404, 400, 409, 503) в SOAP Fault —
        /// стандартный для SOAP способ сообщить об ошибке: код и понятный текст.
        /// </summary>
        private static async Task<T> Run<T>(Func<Task<T>> operation)
        {
            try
            {
                return await operation();
            }
            catch (ServiceException ex)
            {
                throw Fault(FaultCodeName(ex.StatusCode), ex.Message);
            }
        }

        /// <summary>
        /// Код ошибки по правилам SOAP 1.1: Client — виноват запрос (исправьте и повторите),
        /// Server — сбой на стороне сервера; после точки — уточнение причины.
        /// </summary>
        private static string FaultCodeName(int statusCode) => statusCode switch
        {
            StatusCodes.Status400BadRequest => "Client.BadRequest",
            StatusCodes.Status404NotFound => "Client.NotFound",
            StatusCodes.Status409Conflict => "Client.Conflict",
            StatusCodes.Status503ServiceUnavailable => "Server.ServiceUnavailable",
            _ => "Server"
        };

        /// <summary>
        /// Код без пространства имён SoapCore записывает как s:Client.NotFound — в пространстве конверта SOAP,
        /// как требует стандарт. С пространством имён он испортил бы сам элемент faultcode.
        /// </summary>
        private static FaultException Fault(string code, string message) =>
            new(new FaultReason(message), new FaultCode(code), null);
    }
}
