# Spec 064 — Borrado físico de cuenta en cascada y endurecimiento de sesión y pipeline

| Campo | Valor |
|---|---|
| ID | 064 |
| Slug | `borrado-fisico-cuenta-endurecimiento` |
| Estado | En implementación |
| Ola | 1 |
| Tipo | Cambio (sustituye los requisitos 01 y 04 de la spec 060; endurece 004 y 045) |
| Dueño | Rodrigo Sánchez |
| Dependencias | 004, 020, 045, 051, 060, 061 |
| Versión | 1.0.0 |
| Alineado a | `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0 |

---

## 1. Contexto y problema

La auditoría de seguridad del 2026-12-02 detectó tres problemas:

1. **La eliminación de cuenta no es física.** `DELETE /api/v1/users/account` marca `DeletedAtUtc` y conserva el
   documento `users` (correo, nombre y hash de la contraseña). La purga diferida corre en un `BackgroundService` que
   en Lambda no tiene garantía de ejecutarse (el proceso se congela entre invocaciones y se pausa de noche), y aun
   cuando corre solo borra el documento `users`. Quedan sin borrar: `devices`, `notification_settings`,
   `refresh_tokens`, `password_reset_tokens`, `offer_likes`, `offer_favorites`, `saved_offers`, `feed_post_likes`,
   `offer_views`, `shared_offers`, `store_reviews` (con nombre y foto del autor), `sanctions`, y referencias al
   usuario en `content_reports`, `offer_claims` y `media_assets`.
2. **La caché de sesión JWT falla en abierto.** `RedisCacheService.RemoveAsync` descarta los errores; si la
   invalidación falla tras un logout, una baja o una sanción, la instantánea con el `SecurityStamp` anterior sigue
   aceptando tokens hasta su TTL (15 min). Una petición concurrente puede además volver a escribir la instantánea
   vieja después de invalidarla. Un token sin el claim de `SecurityStamp` se acepta sin comparar.
3. **Faltan escáneres bloqueantes** exigidos por el Principio VIII: SAST y detección de secretos no corren en CI.

El responsable del proyecto decidió el 2026-12-02 que la baja sea **física e inmediata** (no lógica).

## 2. Alcance

**Incluye**

- Borrado físico inmediato y en cascada de todos los datos personales del usuario en la misma petición
- Bloqueo previo (marca + rotación de `SecurityStamp` + invalidación de sesión) para que un fallo intermedio nunca
  deje la cuenta utilizable
- Purga de recuperación programada con EventBridge Scheduler para cuentas que quedaron marcadas por un fallo
  intermedio o por la spec 060
- Invalidación de sesión JWT con reintento, doble borrado y aviso auditado si falla; TTL de la instantánea reducido
- Rechazo de tokens de usuario registrado sin claim de `SecurityStamp`
- Jobs de CI bloqueantes de SAST (Semgrep OSS) y secretos (Gitleaks)

**No incluye**

- Exportación de datos previa a la baja ni recuperación de la cuenta
- Retención de huella del correo para evitar evasión de sanciones (queda como riesgo residual registrado)
- Play Integrity del lado del servidor (requiere proyecto de Google Cloud; brecha registrada)

## 3. Actores

- Usuario registrado que elimina su cuenta
- EventBridge Scheduler (invocación directa de la Lambda, sin pasar por API Gateway)
- Operador que consulta la auditoría en CloudWatch

## 4. Requisitos funcionales

| ID | Requisito | Prioridad |
|---|---|---|
| FR-064-01 | Tras validar la contraseña, bloquear la cuenta (marca `DeletedAtUtc`, rotación de `SecurityStamp`, invalidación de sesión y revocación del `jti` en uso) antes de borrar cualquier dato | Must |
| FR-064-02 | Borrar físicamente el documento `users` y, en cascada, todos los documentos ligados al usuario: `devices`, `notification_settings`, `notification_locations`, `refresh_tokens`, `password_reset_tokens`, `offer_likes`, `offer_favorites`, `saved_offers`, `feed_post_likes`, `offer_views`, `shared_offers` (emisor o receptor), `store_reviews` del autor y del comercio, `sanctions`, `friend_requests`, intereses, interacciones, datos de Sensi IA, comercio y foto de perfil | Must |
| FR-064-03 | Desvincular al usuario (`Guid.Empty`) donde el registro pertenece a otra persona o es evidencia: autor de publicaciones y comentarios (spec 061), `content_reports.reporterUserId`, `offer_claims.userId`, `media_assets.ownerId`, respuestas y «me gusta» en reseñas ajenas | Must |
| FR-064-04 | La cascada es idempotente: repetirla sobre una cuenta ya borrada o parcialmente borrada termina sin error | Must |
| FR-064-05 | Un proceso programado (EventBridge Scheduler → Lambda) completa la cascada de toda cuenta con `DeletedAtUtc` anterior a la gracia configurada; la ruta interna solo acepta invocaciones directas de Lambda, nunca tráfico de API Gateway | Must |
| FR-064-06 | La invalidación de sesión JWT reintenta, borra antes y después de persistir el cambio, y si no se confirma registra el evento `SecurityAudit JwtSessionInvalidationFailed` | Must |
| FR-064-07 | Rechazar con 401 el token de usuario registrado que no traiga claim de `SecurityStamp` | Must |
| FR-064-08 | Registrar `SecurityAudit AccountErased` con `UserId` (GUID), resultado y `correlation-id`, sin PII | Must |
| FR-064-09 | CI ejecuta Semgrep (SAST) y Gitleaks (secretos) en todo push y PR a `develop` y `main`, y falla ante hallazgos de severidad alta | Must |

## 5. Requisitos no funcionales

| ID | Requisito | Métrica objetivo |
|---|---|---|
| NFR-064-01 | Bloqueo | Token anterior rechazado con 401 en la petición inmediata siguiente a la confirmación |
| NFR-064-02 | Borrado | 0 documentos con el `UserId` borrado en las colecciones de FR-064-02 al terminar la petición |
| NFR-064-03 | Recuperación | Cuentas marcadas purgadas en ≤ 24 h por el proceso programado |
| NFR-064-04 | Ventana de sesión obsoleta | TTL de la instantánea `JwtSession` ≤ 5 min (configuración) |
| NFR-064-05 | Costo | 0 USD: EventBridge Scheduler (14 M invocaciones/mes gratis), una invocación diaria de Lambda; Semgrep y Gitleaks OSS |
| NFR-064-06 | Configuración | Gracia y lote de purga en `AccountDeletion`, nunca en código |

## 6. Criterios de aceptación

### CA-064-01: Borrado físico

- **Dado** un usuario con dispositivo, favoritos, reseña, solicitud de amistad y sanción
- **Cuando** envía `DELETE /api/v1/users/account` con la contraseña correcta
- **Entonces** recibe `204` y no queda ningún documento con su `UserId` en `users` ni en las colecciones de FR-064-02

### CA-064-02: Token rechazado

- **Dado** un token emitido antes de la baja
- **Cuando** se usa inmediatamente después
- **Entonces** recibe `401`

### CA-064-03: Recuperación tras fallo intermedio

- **Dado** una cuenta con `DeletedAtUtc` anterior a la gracia y datos residuales
- **Cuando** corre la purga programada
- **Entonces** la cascada completa termina y el documento `users` desaparece

### CA-064-04: Ruta interna cerrada

- **Dado** una petición HTTP normal (pruebas o API Gateway) a `POST /internal/maintenance/account-purge`
- **Cuando** llega al servidor
- **Entonces** recibe `404` y no se ejecuta nada

### CA-064-05: Token sin `SecurityStamp`

- **Dado** un token firmado válido de usuario registrado sin el claim de `SecurityStamp`
- **Cuando** se usa en un endpoint autenticado
- **Entonces** recibe `401`

## 7. Contratos

- `DELETE /api/v1/users/account` no cambia de contrato (`204`, `400`, `401`).
- `POST /internal/maintenance/account-purge` es **interna**: no está publicada en API Gateway como ruta propia, no
  figura en OpenAPI público y responde `404` salvo cuando el evento de Lambda trae
  `requestContext.apiId = "sensus-internal-scheduler"`, valor que API Gateway nunca envía.

## 8. Clasificación de datos y retención

| Dato | Clasificación | Retención tras la baja |
|---|---|---|
| Correo, nombre, hash, foto, dispositivos, tokens | Restringido / Confidencial | 0 (borrado en la petición; ≤ 24 h ante fallo) |
| Contenido público anonimizado (spec 061) | Interno | Según su propia spec |
| Auditoría de moderación anonimizada | Interno | 90 días (TTL, spec 061) |
| Logs CloudWatch con `UserId` GUID | Interno | Retención del grupo de logs |
