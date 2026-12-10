// Сборка для Docker (ng build --configuration production,docker): сайт и API открываются с одного адреса,
// nginx пересылает /api на сервер API. Поэтому адрес относительный и CORS не нужен.
export const environment = {
  apiUrl: '/api',
};
