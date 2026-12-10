# Образ API. Сборка из корня репозитория: docker build -f deploy/api.Dockerfile -t deepfake-api .
# Два этапа: в первом SDK собирает программу, во второй (итоговый образ) попадает только результат —
# без исходников и SDK, поэтому образ меньше и в нём нет лишнего.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Сначала только файл проекта и восстановление пакетов: этот слой кэшируется и не пересобирается,
# пока не изменится список пакетов. RuntimeIdentifier=linux-x64 выбирает Linux-версии libtorch и OpenCV (см. csproj).
# Свойство задаётся явно: ключ -r у restore заполняет только список RuntimeIdentifiers, и условие в csproj
# его бы не увидело — восстановились бы пакеты для Windows.
COPY Deepfake_analysis/Deepfake_analysis/Deepfake_analysis.csproj Deepfake_analysis/Deepfake_analysis/
RUN dotnet restore Deepfake_analysis/Deepfake_analysis/Deepfake_analysis.csproj -p:RuntimeIdentifier=linux-x64

COPY Deepfake_analysis/Deepfake_analysis/ Deepfake_analysis/Deepfake_analysis/
RUN dotnet publish Deepfake_analysis/Deepfake_analysis/Deepfake_analysis.csproj -c Release -r linux-x64 \
    --self-contained false --no-restore -p:IncludeModelsInPublish=false -o /app


# Итоговый образ: только среда выполнения ASP.NET. Системные пакеты доустанавливать не нужно:
# нативные библиотеки libtorch идут со своими зависимостями, а OpenCV взят в варианте без графики (slim).
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app

# Модели (~230 МБ) — отдельным слоем до программы: при изменении кода этот слой берётся из кэша.
COPY training/checkpoints/efficientnet_b3/efficientnet_b3.torchscript.pt \
     training/checkpoints/resnet50/resnet50.torchscript.pt \
     training/checkpoints/resnet50_catboost/resnet50_features.torchscript.pt \
     training/checkpoints/resnet50_catboost/resnet50_catboost.onnx \
     models/

COPY --from=build /app .

# База SQLite лежит в /app/data — к этой папке стек подключает том (volume), чтобы данные
# переживали пересоздание контейнера. Программа работает не от root, а от пользователя app.
RUN mkdir -p /app/data && chown $APP_UID /app/data
USER $APP_UID

ENV Urls=http://+:8080 \
    ConnectionStrings__Default="Data Source=/app/data/deepfake.db"
EXPOSE 8080

ENTRYPOINT ["dotnet", "Deepfake_analysis.dll"]
