# WorkSpaceManager

Sistema de reserva y gestión de puestos/salas: microservicios .NET 8, web React y app React Native.
Monorepo modular preparado para entrega continua (POC GPI-II).

## Estructura

| Ruta | Contenido | Versionado / release |
|------|-----------|----------------------|
| `services/booking` | Reservas | tag `booking-vX.Y.Z`, imagen `ghcr.io/andres161757/workspacemanager-booking` |
| `services/space-management` | Edificios, plantas, puestos, salas | `space-management-vX.Y.Z` |
| `services/identity` | Usuarios, roles, grupos, JWT | `identity-vX.Y.Z` |
| `services/audit` | Auditoría | `audit-vX.Y.Z` |
| `services/api-gateway` | Ocelot gateway | `api-gateway-vX.Y.Z` |
| `libs/{Models,DTOs,Common}` | Código compartido → paquetes NuGet en GitHub Packages | `shared-libs-vX.Y.Z` |
| `apps/web`, `apps/mobile` | Frontends | `web-vX.Y.Z` |
| `infra/deploy` | docker-compose del entorno de producción | — |
| `infra/database`, `infra/keycloak` | Scripts SQL y configuración Keycloak | — |
| `scripts/` | Code churn, despliegue (`deploy.sh`) y métricas DORA (`dora.py`) | — |
| `docs/` | Memoria, diapositivas y documentación heredada (`docs/legacy`) | — |

Cada servicio tiene `src/`, `tests/unit`, `tests/integration`, `Dockerfile` y su propio `CHANGELOG.md`.
Las versiones de dependencias NuGet son centrales (`Directory.Packages.props`) y las reglas de build/clean code comunes (`Directory.Build.props`, `.editorconfig`).

## Flujo de trabajo

- Trunk-based: ramas cortas desde `main`, PR obligatoria con checks en verde y revisión de CODEOWNERS.
- Títulos de commit/PR en **Conventional Commits** con el servicio como scope: `feat(booking): ...`, `fix(identity): ...`.
- `release-please` abre una PR de release **por componente** con el changelog y el bump SemVer; al mergearla se crea el tag, se publica la imagen y se despliega.

## Entrega y métricas DORA

| Workflow | Qué hace |
|---|---|
| `ci.yml` / `pr-checks.yml` | Integración continua aislada por servicio y controles transversales |
| `release.yml` | release-please → tag por componente → imagen en GHCR / NuGet → `deploy.yml` |
| `deploy.yml` | Despliegue en producción (runner self-hosted del laboratorio) registrado en la Deployments API, con rollback automático e incidente si no queda sano |
| `health-monitor.yml` | Sondeo cada 5 min: abre y cierra issues `incident` (ticketing) |
| `dora.yml` | Frecuencia de despliegue, lead time, CFR y MTTR → resumen, `dora.json` e issue fijado |

Las definiciones están en [docs/dora.md](docs/dora.md) y el montaje del entorno en [infra/deploy/README.md](infra/deploy/README.md).

## Desarrollo local

```bash
dotnet build WorkSpaceManager.sln          # libs por ProjectReference
dotnet build -p:UseSharedPackages=true     # libs desde GitHub Packages (como en release)
docker build -f services/booking/Dockerfile -t booking:dev .
cp infra/deploy/.env.example infra/deploy/.env   # rellenar secretos
docker compose -f infra/deploy/docker-compose.yml up -d
```

Los secretos (cadena de conexión, `JWT__Secret`, `Keycloak__ClientSecret`) **no** van en `appsettings.json`: se inyectan como variables de entorno.
