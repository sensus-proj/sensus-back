# Plan 064 — Borrado físico de cuenta en cascada y endurecimiento de sesión y pipeline

| Campo | Valor |
|---|---|
| Spec | [`spec.md`](spec.md) |
| Estado del plan | Implementado |
| Versión | 1.0.0 |
| Constitution Check | PASS (riesgos residuales registrados en §6) |
| Alineado a | `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0 |

## 1. Resumen técnico

| Capa | Cambio |
|---|---|
| Application | Puerto `IAccountDataEraser`; comando `EraseAccountDataCommand` (cascada única, idempotente); `DeleteAccountCommandHandler` bloquea y delega; `PurgeDeletedAccountsCommandHandler` reutiliza la cascada; `IConfirmingCacheInvalidator` y `JwtCacheKeys.InvalidateJwtSessionAsync` con reintento y auditoría; `AccountDeletionSettings.PurgeGraceMinutes` |
| Infrastructure | `MongoAccountDataEraser` (borra y desvincula por campos indexados); índices nuevos `ix_password_reset_tokens_user`, `ix_shared_offers_recipient`, `ix_feed_post_likes_user`, `ix_store_reviews_liked_by`; `RedisCacheService` implementa `IConfirmingCacheInvalidator` |
| Api | `InternalMaintenanceEndpoints` (`POST /internal/maintenance/account-purge`, solo evento del programador); `OnTokenValidated` rechaza tokens sin `SecurityStamp`; `DeletedAccountPurgeBackgroundService` solo fuera de Lambda |
| Infra (CDK) | `SensusInfraStack.AccountPurge.cs`: rol de Scheduler con `lambda:InvokeFunction` sobre el ARN exacto de la API y `CfnSchedule` diario 09:30 `America/Mexico_City` |
| CI | Jobs `sast-semgrep` y `secrets-gitleaks` bloqueantes; corrección de 3 inyecciones de shell en `ai-evals.yml` y `deploy-serverless.yml` |

## 2. Flujo de eliminación

1. Validar sesión y contraseña (sin cambios de contrato).
2. **Bloqueo** (FR-064-01): invalidar instantánea JWT → `MarkAsDeleted` (rota `SecurityStamp`, `Estatus=false`) →
   invalidar de nuevo → revocar el `jti` en uso.
3. **Cascada** (`EraseAccountDataCommand`): foto (Cloudinary + CDN) → spec 061 (anonimiza, cancela apartados, copia
   auditoría) → comercio → Sensi IA → ubicaciones → amistades → intereses → interacciones → `IAccountDataEraser` →
   **documento `users` al final** → cachés.
4. Si la cascada falla: la respuesta sigue siendo `204` (la cuenta ya está bloqueada, sin vuelta atrás) y se registra
   `SecurityAudit AccountErasureDeferred`. La purga programada la completa en ≤ 24 h.

La cascada rechaza (`User.NotLocked`) cualquier cuenta que no esté bloqueada: la purga nunca puede borrar una cuenta activa.

## 3. Datos e índices

Toda operación de `MongoAccountDataEraser` filtra por un campo con índice: `devices(userId,deviceId)`,
`notification_settings(userId)`, `refresh_tokens(userId,revokedAtUtc)`, `password_reset_tokens(userId)` **nuevo**,
`offer_likes(userId,offerId)`, `offer_favorites(userId,createdAtUtc)`, `saved_offers(userId,offerId)`,
`feed_post_likes(userId)` **nuevo**, `offer_views(userId,offerId,viewedOn)`, `sanctions(userId,startsAtUtc)`,
`shared_offers(senderUserId,…)` y `(recipientUserId)` **nuevo**, `store_reviews(authorUserId)`, `(merchantId,…)`,
`(replies.authorUserId)` y `(likedByUserIds)` **nuevo**, `content_reports(reporterUserId,…)`,
`offer_claims(userId,createdAtUtc)`, `media_assets(ownerId,createdAtUtc)`.

## 4. Seguridad — modelo de amenazas (STRIDE)

| Amenaza | Vector | Control |
|---|---|---|
| **S**poofing | Llamar la ruta interna desde Internet | `requestContext.apiId` lo fija API Gateway; solo el rol del programador tiene `lambda:InvokeFunction` además de API Gateway; respuesta 404 sin detalle |
| **T**ampering | Token sin sello forjado con la clave | Firma HMAC obligatoria + rechazo sin `SecurityStamp` (FR-064-07) |
| **R**epudiation | Baja sin rastro | `AccountDeletionRequested`, `AccountErased`, `AccountErasureDeferred`, `DeletedAccountPurged` con `correlation-id` y GUID, sin PII |
| **I**nformation disclosure | PII residual tras la baja | Cascada completa e índices; desvinculación con `Guid.Empty` en registros ajenos |
| **D**enial of service | Purga masiva | Lote máximo de 100 por ejecución y gracia de 60 min; cada cuenta aislada con `try/catch` |
| **E**levation of privilege | Instantánea JWT obsoleta tras baja, logout o sanción | Doble invalidación, reintento confirmado en Redis, auditoría y TTL `JwtSession` 5 min |

## 5. Pruebas

| Tipo | Archivo |
|---|---|
| Unitarias | `DeleteAccountCommandHandlerTests`, `EraseAccountDataCommandHandlerTests`, `PurgeDeletedAccountsCommandHandlerTests`, `JwtSessionCacheTests`, `UserInterestsTests` |
| Integración (API) | `DeleteAccountEndpointTests`, `Security/AccountErasureHardeningTests` |
| Integración (MongoDB real, Testcontainers) | `Persistence/MongoAccountDataEraserTests` |
| Infra | `SensusInfraStackTests.AccountPurgeSchedule_InvokesApiFunctionWithInternalSchedulerEvent` (incluye cdk-nag) |

## 6. Constitution Check

| Principio | Decisión | Evidencia |
|---|---|---|
| I. Especificación y trazabilidad | PASS | Spec 064 con 4 artefactos; FR-064-01 a FR-064-09 |
| II. Clean Architecture | PASS | Puerto en Application, Mongo en Infrastructure, endpoint en Api |
| III. CQRS y contratos | PASS | Un handler por comando; contrato `DELETE /users/account` sin cambios |
| IV. Seguridad y privacidad | PASS | Borrado físico inmediato, retención declarada (§8 de la spec) |
| V. Verificación automatizada | PASS | Unitarias, integración con MongoDB real e infra |
| VI. Costo cero e IaC | PASS | Scheduler y Lambda en nivel gratuito; recursos en CDK |
| VII. Rendimiento y observabilidad | PASS | Consultas indexadas, lote acotado, eventos `SecurityAudit` |
| VIII. DevSecOps / STRIDE | PASS | STRIDE §4; SAST y secretos bloqueantes |

**Riesgos residuales:** (1) sin huella del correo, un usuario sancionado puede borrar su cuenta y registrarse de nuevo;
(2) si Redis no confirma la invalidación, la instantánea obsoleta vive hasta 5 min (auditado); (3) otros
`BackgroundService` (expiración de ofertas y apartados) comparten la limitación de Lambda y quedan fuera de esta spec.

## 7. Costo

0 USD/mes: EventBridge Scheduler (14 M invocaciones gratis), 30 invocaciones Lambda/mes, Semgrep y Gitleaks OSS.
