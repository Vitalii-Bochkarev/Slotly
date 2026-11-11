# Измеренное покрытие

Отчёты показаны отдельно: проценты branch coverage разных запусков не складываются и не объявляются объединённым покрытием.

## HTTP / PostgreSQL integration tests

| Сборка | Line coverage | Branch coverage |
| --- | --- | --- |
| Slotly.Api | 74,24% (415/559) | 60,37% (99/164) |
| Slotly.Domain | 91,39% (244/267) | 64,84% (142/219) |
| Slotly.Infrastructure | 95,09% (252/265) | 79,25% (84/106) |

| Ключевой компонент | Line coverage | Branch coverage |
| --- | --- | --- |
| Slotly.Api.Controllers.AvailabilityController | 85,71% (12/14) | 80,00% (8/10) |
| Slotly.Api.Controllers.BookingsController | 93,33% (56/60) | 82,35% (28/34) |
| Slotly.Api.Controllers.MasterSchedulesController | 66,97% (73/109) | 62,50% (25/40) |
| Slotly.Api.Controllers.MastersController | 87,50% (105/120) | 56,25% (18/32) |
| Slotly.Api.Controllers.SalonSchedulesController | 26,60% (25/94) | 20,83% (5/24) |
| Slotly.Api.Controllers.ServicesController | 91,67% (66/72) | 60,00% (12/20) |
| Slotly.Domain.Availability.AvailabilityCalculator | 95,08% (58/61) | 80,00% (32/40) |
| Slotly.Domain.Bookings.BookingRules | 88,46% (46/52) | 49,23% (32/65) |
| Slotly.Domain.Scheduling.SalonScheduleRules | 89,47% (17/19) | 53,85% (14/26) |
| Slotly.Domain.Scheduling.ScheduleRules | 88,14% (52/59) | 71,79% (56/78) |
| Slotly.Infrastructure.Availability.AvailabilityService | 92,86% (52/56) | 71,43% (10/14) |
| Slotly.Infrastructure.Bookings.BookingService | 88,61% (70/79) | 74,00% (37/50) |

## Unit / component tests

| Сборка | Line coverage | Branch coverage |
| --- | --- | --- |
| Slotly.Api | 24,15% (135/559) | 34,76% (57/164) |
| Slotly.Domain | 97,75% (261/267) | 94,98% (208/219) |
| Slotly.Infrastructure | 84,15% (223/265) | 79,25% (84/106) |

| Ключевой компонент | Line coverage | Branch coverage |
| --- | --- | --- |
| Slotly.Api.Controllers.AvailabilityController | 50,00% (7/14) | 50,00% (5/10) |
| Slotly.Api.Controllers.BookingsController | 100,00% (60/60) | 94,12% (32/34) |
| Slotly.Api.Controllers.MasterSchedulesController | 0,00% (0/109) | 0,00% (0/40) |
| Slotly.Api.Controllers.MastersController | 0,00% (0/120) | 0,00% (0/32) |
| Slotly.Api.Controllers.SalonSchedulesController | 34,04% (32/94) | 54,17% (13/24) |
| Slotly.Api.Controllers.ServicesController | 25,00% (18/72) | 35,00% (7/20) |
| Slotly.Domain.Availability.AvailabilityCalculator | 100,00% (61/61) | 90,00% (36/40) |
| Slotly.Domain.Bookings.BookingRules | 100,00% (52/52) | 95,38% (62/65) |
| Slotly.Domain.Scheduling.SalonScheduleRules | 100,00% (19/19) | 96,15% (25/26) |
| Slotly.Domain.Scheduling.ScheduleRules | 100,00% (59/59) | 96,15% (75/78) |
| Slotly.Infrastructure.Availability.AvailabilityService | 82,14% (46/56) | 57,14% (8/14) |
| Slotly.Infrastructure.Bookings.BookingService | 59,49% (47/79) | 68,00% (34/50) |
