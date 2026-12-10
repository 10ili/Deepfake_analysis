using Deepfake_analysis.Models;
using Microsoft.EntityFrameworkCore;

namespace Deepfake_analysis.Data
{
    /// <summary>Создаёт базу при первом запуске и заполняет её начальными данными.</summary>
    public static class DbInitializer
    {
        public static async Task InitializeAsync(AppDbContext db, string lockFilePath)
        {
            // Копий сервера может быть несколько (Docker Swarm), и стартуют они одновременно с одной базой.
            // Базу и начальные данные создаёт та копия, что первой захватила файл-замок; остальные ждут
            // и затем видят готовую базу. Замок снимает операционная система, даже если процесс упал.
            await using var initLock = await AcquireLockAsync(lockFilePath);

            // Если файла базы нет — создаёт его и все таблицы по моделям; если есть — ничего не делает.
            await db.Database.EnsureCreatedAsync();

            if (await db.Users.AnyAsync())
                return;

            db.Users.AddRange(CreateUser("admin", "admin123", Roles.Admin), CreateUser("user", "user123", Roles.User));
            db.Detectors.AddRange(
                CreateDetector("EfficientNet-B3", DetectorModel.EfficientNetB3),
                CreateDetector("ResNet50", DetectorModel.ResNet50),
                CreateDetector("ResNet50 + CatBoost", DetectorModel.ResNet50CatBoost));

            await db.SaveChangesAsync();
        }

        /// <summary>Открывает файл без права совместного доступа: пока он открыт, другой процесс открыть его не сможет.</summary>
        private static async Task<FileStream> AcquireLockAsync(string path)
        {
            var deadline = DateTime.UtcNow.AddMinutes(1);
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(200);   // замок занят другой копией — подождать и попробовать снова
                }
            }
        }

        private static User CreateUser(string login, string password, string role)
        {
            var user = new User { Login = login, Role = role };
            user.SetPassword(password);
            return user;
        }

        private static Detector CreateDetector(string name, DetectorModel model)
        {
            var detector = new Detector { Name = name, Model = model };
            detector.SetThreshold(0.5);
            return detector;
        }
    }
}
