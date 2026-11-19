// Только ручная/headless-проверка UI: эти данные не импортируются приложением или production-сборкой.
import { createServer } from 'node:http'
const services = [
  { id: 1, name: 'Стрижка и укладка', description: 'Форма, которая подходит именно вам.', durationMinutes: 60, price: 1800, isActive: true },
  { id: 2, name: 'Уход за волосами', description: 'Подбор ухода вместе с мастером.', durationMinutes: 90, price: 2400, isActive: true },
  { id: 3, name: 'Маникюр', description: 'Уход за руками и аккуратная форма.', durationMinutes: 60, price: 1500, isActive: true },
]
const masters = [{ id: 1, firstName: 'Анна', lastName: 'Тестовая', description: 'Стрижки и уход за волосами', isActive: true }, { id: 2, firstName: 'Мария', lastName: 'Тестовая', description: 'Уход за руками', isActive: true }]
const server = createServer(async (request, response) => {
  const url = new URL(request.url, 'http://127.0.0.1')
  let payload
  if (url.pathname === '/api/salon/info') payload = { timeZoneId: 'Asia/Barnaul', today: '2030-01-07' }
  else if (url.pathname === '/api/services') payload = services
  else if (url.pathname === '/api/masters') payload = masters
  else if (url.pathname === '/api/masters/1/services') payload = services.slice(0, 2)
  else if (url.pathname === '/api/masters/2/services') payload = services.slice(2)
  else if (url.pathname === '/api/availability') payload = { date: url.searchParams.get('date'), masterId: Number(url.searchParams.get('masterId')), serviceId: Number(url.searchParams.get('serviceId')), durationMinutes: 60, slots: [10, 11, 12, 14, 15, 16].map(hour => ({ startTime: `${hour}:00:00`, endTime: `${hour + 1}:00:00` })) }
  else if (url.pathname === '/api/bookings' && request.method === 'POST') {
    let body = ''; for await (const part of request) body += part
    payload = { ...JSON.parse(body), id: 42, endTime: '11:00:00', status: 0, createdAtUtc: '2030-01-01T00:00:00Z' }
    response.statusCode = 201
  } else { response.statusCode = 404; payload = { message: 'Тестовый маршрут не найден.' } }
  response.setHeader('Content-Type', 'application/json; charset=utf-8'); response.end(JSON.stringify(payload))
})
server.listen(5056, '127.0.0.1', () => console.log('UI fixture: http://127.0.0.1:5056 (mock only; no database)'))
process.stdin.on('data', input => { if (String(input).trim() === 'stop') { server.close(); process.stdin.pause() } })
