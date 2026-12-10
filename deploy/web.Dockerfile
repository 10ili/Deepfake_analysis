# Образ клиента: Angular собирается в статические файлы, их раздаёт nginx.
# Сборка из корня репозитория: docker build -f deploy/web.Dockerfile -t deepfake-web .

FROM node:24-alpine AS build
WORKDIR /src
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
# Конфигурация docker: API по относительному адресу /api (см. src/environments/environment.docker.ts).
RUN npx ng build --configuration production,docker


FROM nginx:alpine
COPY deploy/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/frontend/browser /usr/share/nginx/html
