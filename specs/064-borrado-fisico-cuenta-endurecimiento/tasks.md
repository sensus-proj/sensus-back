# Tareas 064 — Borrado físico de cuenta en cascada y endurecimiento de sesión y pipeline

| Campo | Valor |
|---|---|
| Spec | [`spec.md`](spec.md) |
| Plan | [`plan.md`](plan.md) |
| Checklist | [`checklist.md`](checklist.md) |
| Estado | Implementado; pendiente despliegue y verificación en AWS |
| Alineado a | `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0 |

## Tareas

| ID | Tarea | Capa | Requisito | Depende | Estado |
|---|---|---|---|---|---|
| T064-01 | Puerto `IAccountDataEraser` y `AccountErasureSummary` | Application | FR-064-02 | — | Hecho |
| T064-02 | `MongoAccountDataEraser` con borrado y desvinculación | Infrastructure | FR-064-02, FR-064-03, FR-064-04 | T064-01 | Hecho |
| T064-03 | Índices `password_reset_tokens`, `shared_offers`, `feed_post_likes`, `store_reviews` | Infrastructure | NFR-064-02 | T064-02 | Hecho |
| T064-04 | `EraseAccountDataCommand` con borrado del documento al final y rechazo de cuentas activas | Application | FR-064-02, FR-064-04, FR-064-08 | T064-01 | Hecho |
| T064-05 | `DeleteAccountCommandHandler`: bloqueo previo, revocación de `jti` y delegación | Application | FR-064-01 | T064-04 | Hecho |
| T064-06 | `PurgeDeletedAccountsCommandHandler` sobre la cascada, aislando fallos por cuenta | Application | FR-064-05 | T064-04 | Hecho |
| T064-07 | Ruta interna `POST /internal/maintenance/account-purge` protegida por `apiId` | Api | FR-064-05 | T064-06 | Hecho |
| T064-08 | Schedule CDK diario y rol de mínimo privilegio | Infra | FR-064-05, NFR-064-05 | T064-07 | Hecho |
| T064-09 | Job local de purga solo fuera de Lambda; `PurgeGraceMinutes` en configuración | Api | NFR-064-06 | T064-06 | Hecho |
| T064-10 | `IConfirmingCacheInvalidator` + reintento y auditoría; TTL `JwtSession` 5 min | Application / Infrastructure | FR-064-06, NFR-064-04 | — | Hecho |
| T064-11 | Rechazo de tokens sin `SecurityStamp` | Api | FR-064-07 | — | Hecho |
| T064-12 | Jobs CI `sast-semgrep` y `secrets-gitleaks`; corrección de inyección de shell en workflows | CI | FR-064-09 | — | Hecho |
| T064-13 | Pruebas unitarias, de integración (MongoDB real) e infra | Tests | NFR-064-01, NFR-064-02 | T064-02…T064-11 | Hecho |
| T064-14 | Desplegar y verificar en CloudWatch `DeletedAccountPurged` tras la primera ejecución programada | Operación | NFR-064-03 | T064-08 | Pendiente (requiere merge a `main`) |

## Notas de ejecución

- La spec 064 sustituye los requisitos 01 (conservar la PII durante la retención) y 04 (purga a 30 días) de la spec 060. Las cuentas
  que la spec 060 dejó marcadas se purgan en la primera ejecución programada.
- `IUserRepository.PurgeDeletedAsync` queda sin uso en producción; se retira en una limpieza posterior.
