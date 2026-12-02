# Plan 063 — Ofertas guardadas con alerta de stock bajo (`SavedOffer`)

| Campo | Valor |
|---|---|
| Spec | [`spec.md`](spec.md) |
| Estado del plan | Retro-spec alineada a implementación |
| Versión | 1.0.0 |
| Constitution Check | PASS |
| Alineado a | `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0 |

## 1. Resumen técnico

La capacidad 063 utiliza el puerto `ISavedOfferRepository` en `Sensus.Domain`, los casos de uso `GetSavedOffersQuery` y `ToggleSavedOfferCommand` más `LowStockAlertNotifier` en `Sensus.Application`, el repositorio `MongoSavedOfferRepository` sobre `saved_offers` en `Sensus.Infrastructure` y los endpoints `/api/v1/users/saved-offers` en `UserEndpoints.cs`.

## 2. Constitution Check

| Principio | Decisión | Evidencia |
|---|---|---|
| I. Especificación y trazabilidad | PASS | Spec `063-ofertas-guardadas` con 4 artefactos + `contracts/openapi.yaml` |
| II. Clean Architecture | PASS | Repositorio en Domain, handlers CQRS en Application, MongoDB en Infrastructure |
| III. CQRS y contratos | PASS | `GetSavedOffersQuery` y `ToggleSavedOfferCommand` con `SavedOfferToggleResultDto` |
| IV. Seguridad y privacidad | PASS | `RegisteredUserPolicy` + `FavoritesPolicy` / `ReadHeavyPolicy` |
| V. Verificación automatizada | PASS | Unitarias (`CancelAndMyClaimsTests`) + integración (`SavedOffersAndClaimCancelEndpointsTests`) |
| VI. Costo cero e IaC | PASS | 0 USD incrementales |
| VII. Rendimiento y observabilidad | PASS | Índices dedicados en `saved_offers` |
| VIII. DevSecOps / STRIDE | PASS | Sin exposición de PII; protección contra invitado y rate limit |
