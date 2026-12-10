# Métricas DORA

Las cuatro métricas se calculan con `scripts/dora.py` (workflow `DORA metrics`). Sus datos los genera el propio pipeline y se guardan en GitHub:

```
merge en main ──► release.yml ──► release-please: PR de release (changelog + SemVer)
                                   └─ merge PR ──► tag <svc>-vX.Y.Z ──► imagen GHCR ──► deploy.yml
deploy.yml (runner self-hosted "production", laboratorio)
  ├─ POST /deployments  {environment: production, ref: tag, payload: {service, version, tag, kind}}
  ├─ scripts/deploy.sh  docker compose + HEALTHCHECK, rollback automático
  ├─ POST /deployments/{id}/statuses  success | failure
  └─ si falla ──► issue "incident" (ticketing), cerrado al restaurar
health-monitor.yml (runner "monitor", sondeo cada 30 s) ──► abre o cierra issues "incident"
dora.yml ──► resumen del run + dora.json (artefacto) + issue fijado "📊 DORA metrics"
```

| Métrica | Origen de los datos | Cálculo |
|---|---|---|
| **a. Frecuencia de despliegue** | Deployments API, `environment=production`, último status `success`, `kind` ∈ {release, hotfix} | Número de despliegues correctos en la ventana (30 días por defecto) / semanas y / meses. También por servicio. Los rollbacks se cuentan aparte. |
| **b. Lead time for changes** | Rango git `tag anterior..tag` filtrado por `services/<svc>` y `libs/`; `GET /commits/{sha}/pulls` y `GET /pulls/{n}/commits` | Para cada commit que llega a producción: hora del status `success` del despliegue − hora del **primer commit de su PR**. Se excluyen los commits de release de release-please. Se da la mediana. |
| **c. Change Failure Rate** | Status de cada despliegue, issues `incident` (citan el tag desplegado) y despliegues `rollback`/`hotfix` | % de despliegues release/hotfix que acabaron en `failure`, que son el último despliegue de su tag antes de un incidente que lo cita, o que fueron sustituidos por un rollback o un hotfix. Los incidentes cerrados como *not planned* (duplicados o falsas alarmas) no cuentan, y tampoco los que tienen Resolución `configuración` (causa operativa, no un cambio), aunque esos sí cuentan para el MTTR. |
| **d. MTTR** | Issues con la etiqueta `incident` | `closed_at − created_at`. Un incidente se abre al saltar la alerta (monitor o deploy no sano) y se cierra al restaurar el servicio (monitor, rollback o a mano). Se dan la media y la mediana. |

Los niveles Elite, High, Medium y Low siguen los umbrales del informe *State of DevOps*:
- Frecuencia de despliegue: Elite ≥ diaria, High ≥ semanal, Medium ≥ mensual.
- Lead time: Elite < 1 día, High < 1 semana, Medium < 1 mes.
- CFR: Elite ≤ 5 %, High ≤ 10 %, Medium ≤ 15 %.
- MTTR: Elite < 1 h, High < 1 día, Medium < 1 semana.

## Operativa

- **Versión inicial o reconstruir producción:** *Actions → Release → Run workflow* con `services=identity,audit,...`. Publica la imagen de la versión del manifest y la despliega.
- **Rollback manual:** *Actions → Deploy → Run workflow*, con el servicio, la versión anterior y `kind=rollback`. Cuenta como fallo del despliegue que sustituye.
- **Hotfix:** una PR `fix(<svc>): ...` genera una release *patch*. Para que cuente como hotfix se lanza `Deploy` con `kind=hotfix`.
- **Incidente manual:** *Issues → New → Incidente en producción*. Hay que indicar el tag afectado y cerrarlo al restaurar el servicio.
- **Métricas a demanda:** *Actions → DORA metrics → Run workflow*, o en local:
  `GITHUB_TOKEN=$(gh auth token) GITHUB_REPOSITORY=andres161757/WorkSpaceManager scripts/dora.py --days 30`.
