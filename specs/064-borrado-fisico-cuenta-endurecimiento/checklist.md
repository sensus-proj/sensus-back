# Checklist 064 — Borrado físico de cuenta en cascada y endurecimiento de sesión y pipeline

Alineado a `constitution.md` v3.0.0 · `AGENTS.md` v3.0.0.

## A. Antes de empezar (Definition of Ready)

- [x] Decisión del responsable: baja física e inmediata (2026-12-02)
- [x] Hallazgos de la auditoría de seguridad documentados en la spec (§1)
- [x] Criterios de aceptación medibles (CA-064-01 a CA-064-05)
- [x] Costo declarado: 0 USD (NFR-064-05)

## B. Específicos de este spec

- [x] El bloqueo ocurre antes de borrar cualquier dato (`DeleteAccountCommandHandlerTests.Handle_ShouldLockAccountBeforeErasingData`)
- [x] No queda ningún documento con el `UserId` en las colecciones de FR-064-02 (`MongoAccountDataEraserTests`, MongoDB real)
- [x] Los datos de otros usuarios no se tocan (mismo test)
- [x] La cascada es idempotente (`EraseAsync_ShouldBeIdempotent`)
- [x] La cascada rechaza cuentas activas (`Handle_ShouldRefuseToEraseAnActiveAccount`)
- [x] La ruta interna responde 404 al tráfico HTTP normal (`AccountErasureHardeningTests`)
- [x] Token sin `SecurityStamp` → 401 (`AccountErasureHardeningTests`)
- [x] Schedule y rol en CDK con cdk-nag en verde (`SensusInfraStackTests`)
- [x] Semgrep y Gitleaks ejecutados en local sin hallazgos tras las correcciones
- [ ] Primera ejecución programada verificada en CloudWatch (T064-14, tras el despliegue)

## C. Antes de entregar (Definition of Done)

- [x] Código en la capa correcta; prueba de arquitectura en verde
- [x] Pruebas unitarias y de integración añadidas y en verde
- [x] Contrato público sin cambios; ruta interna documentada en la spec (§7)
- [x] IaC actualizada y probada con `Template` + cdk-nag
- [x] Logs `SecurityAudit` sin PII y con `correlation-id`
- [ ] `cdk diff` revisado en CI antes del despliegue

## D. Constitution Check

- [x] Ocho principios en PASS (plan §6), riesgos residuales registrados

## E. Evidencia

| Artefacto | Ubicación | Estado |
|---|---|---|
| Spec | [`spec.md`](spec.md) | ☑ |
| Plan | [`plan.md`](plan.md) | ☑ |
| Tareas | [`tasks.md`](tasks.md) | ☑ |
| Pruebas unitarias | `tests/Sensus.Application.UnitTests/Users/Commands/` | ☑ |
| Pruebas de integración | `tests/Sensus.IntegrationTests/Security/`, `Persistence/MongoAccountDataEraserTests.cs`, `Users/DeleteAccountEndpointTests.cs` | ☑ |
| Infra | `infra/tests/Sensus.Infra.Tests/SensusInfraStackTests.cs` | ☑ |
| Contrato OpenAPI | Sin cambios públicos | ☑ |

## F. Registro

| Fecha | Responsable | Resultado | Observaciones |
|---|---|---|---|
| 2026-12-02 | Rodrigo Sánchez / Claude | Implementado en local | Unitarias, integración con MongoDB real e infra en verde; pendiente despliegue |
