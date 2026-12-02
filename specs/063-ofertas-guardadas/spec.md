# Spec 063 — Ofertas guardadas con alerta de stock bajo (`SavedOffer`)

| Campo | Valor |
|---|---|
| ID | 063 |
| Slug | `ofertas-guardadas` |
| Estado | Implementado (retro-spec) |
| Ola | 5 |
| Tipo | Retro-spec |
| Dueño | Equipo Sensus |
| Depende de | [001](../001-registro-usuario/spec.md), [032](../032-detalle-oferta-y-vistas/spec.md), [033](../033-apartado-con-qr/spec.md), [044](../044-ajustes-notificaciones/spec.md) |
| Versión | 1.0.0 |
| Alineado a | `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0 |

---

## 1. Contexto y problema

Permitir que usuarios registrados marquen o desmarquen ofertas de su interés mediante chincheta (`/api/v1/users/saved-offers`) sin apartar ni descontar stock del inventario, y recibir notificaciones push cuando el stock disponible cruce umbrales bajos configurados.

> **Diferencia explícita con Spec 038 (`favoritos`):** `GET/POST /api/v1/users/favorites` gestiona favoritos paginados con señal de afinidad para el feed (`Spec 042`). La Spec 063 documenta el mecanismo independiente `SavedOffer` (`saved_offers`) orientado al seguimiento de interés y alertas de inventario bajo.

## 2. Alcance

**Incluye**

- Consulta de IDs de ofertas guardadas del usuario autenticado (`GET /api/v1/users/saved-offers`).
- Alternancia (*toggle*) de oferta guardada (`POST /api/v1/users/saved-offers/{id}`) sin modificar `Offer.Stock`.
- Disparo de alertas push por umbral de stock bajo (`LowStockAlertNotifier`) respetando dispositivos activos y preferencias de notificación.

**No incluye**

- Reserva o bloqueo de unidades de inventario (cubierto por Spec 033).

## 3. Actores

- Usuario autenticado registrado (`RegisteredUserPolicy`).
- Invitado (rechazado con `403 Forbidden`).

## 4. Requisitos funcionales

| ID | Requisito | Prioridad |
|---|---|---|
| `FR-063-01` | Exponer `GET /api/v1/users/saved-offers` para listar los identificadores (`Guid`) de ofertas guardadas por el usuario autenticado | Must |
| `FR-063-02` | Exponer `POST /api/v1/users/saved-offers/{id}` para alternar la marca de oferta guardada devolviendo `SavedOfferToggleResultDto` (`OfferId`, `Saved`) y rechazando ofertas inexistentes con `404` | Must |
| `FR-063-03` | Garantizar que marcar o desmarcar una oferta guardada nunca reserve ni modifique el stock de `Offer` | Must |
| `FR-063-04` | Evaluar umbrales de stock bajo y notificar por push a los usuarios interesados sin duplicar alertas por el mismo umbral | Should |

## 5. Requisitos no funcionales

| ID | Requisito | Métrica objetivo |
|---|---|---|
| `NFR-063-01` | Seguridad y aislamiento: `RegisteredUserPolicy`, límite `FavoritesPolicy` en escritura, `ReadHeavyPolicy` en lectura | 100 % endpoints protegidos |
| `NFR-063-02` | Persistencia indexada en MongoDB (`saved_offers`) | Índice único `(UserId, OfferId)` e índice por `OfferId` |

## 6. Criterios de aceptación

### CA-063-01

- **Dado** un usuario registrado y una oferta existente
- **Cuando** envía `POST /api/v1/users/saved-offers/{id}`
- **Entonces** responde `200 OK` con `{ offerId, saved }` sin alterar `Offer.Stock`, y `GET /api/v1/users/saved-offers` refleja el ID guardado.

### CA-063-02

- **Dado** una petición sin token o con token de invitado
- **Cuando** accede a `GET /api/v1/users/saved-offers` o `POST /api/v1/users/saved-offers/{id}`
- **Entonces** recibe `401 Unauthorized` o `403 Forbidden`, respectivamente.

## 7. Contratos expuestos

| Método | Ruta | Autorización |
|---|---|---|
| `GET` | `/api/v1/users/saved-offers` | JWT (`RegisteredUserPolicy`) |
| `POST` | `/api/v1/users/saved-offers/{id}` | JWT (`RegisteredUserPolicy`) |
