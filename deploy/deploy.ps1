# Сборка образов и развёртывание стека в Docker Swarm.
#   .\deploy\deploy.ps1              — собрать образы с тегом latest и развернуть
#   .\deploy\deploy.ps1 -Tag 1.3.0   — собрать с тегом 1.3.0: Swarm обновит сервисы по очереди (rolling update)
#   .\deploy\deploy.ps1 -Remove      — остановить и удалить стек (том с базой остаётся)
param(
    [string]$Tag = "latest",
    [string]$StackName = "deepfake",
    [switch]$Remove
)
# Ошибки docker проверяются по коду возврата ($LASTEXITCODE): ход сборки docker пишет в поток ошибок,
# и режим ErrorActionPreference = Stop в Windows PowerShell 5.1 принял бы его за сбой.
$deploy = $PSScriptRoot
$root = Split-Path $deploy -Parent

if ($Remove) {
    docker stack rm $StackName
    return
}

# Swarm должен быть включён (один раз на машине).
if ((docker info --format "{{.Swarm.LocalNodeState}}") -ne "active") {
    docker swarm init
}

# Секрет — случайный ключ подписи JWT. Создаётся один раз и в git не попадает (deploy/secrets в .gitignore).
$secret = Join-Path $deploy "secrets\jwt_key.txt"
if (-not (Test-Path $secret)) {
    New-Item -ItemType Directory -Force (Split-Path $secret) | Out-Null
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    [System.IO.File]::WriteAllText($secret, [Convert]::ToBase64String($bytes))
    Write-Host "Создан новый ключ JWT: $secret"
}

docker build -f "$deploy\api.Dockerfile" -t "deepfake-api:$Tag" $root
if ($LASTEXITCODE -ne 0) { throw "Сборка образа API не удалась" }
docker build -f "$deploy\web.Dockerfile" -t "deepfake-web:$Tag" $root
if ($LASTEXITCODE -ne 0) { throw "Сборка образа клиента не удалась" }

# Путь к секрету в стеке относительный, поэтому разворачиваем из папки deploy.
$env:TAG = $Tag
Push-Location $deploy
try {
    docker stack deploy -c docker-stack.yml $StackName
    if ($LASTEXITCODE -ne 0) { throw "Развёртывание стека не удалось" }
} finally {
    Pop-Location
}

Write-Host ""
Write-Host "Готово. Сайт: http://localhost:8081"
Write-Host "API напрямую (REST и SOAP для других систем): http://localhost:8082   WSDL: http://localhost:8082/soap/analysis?wsdl"
Write-Host "Состояние сервисов: docker stack services $StackName"
