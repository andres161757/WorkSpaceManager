# Entorno de producción (laboratorio virtual)

La máquina del laboratorio ejecuta los contenedores con `docker compose`. Además, aloja un **runner self-hosted** de GitHub Actions con la etiqueta `production`, que es el que usan `deploy.yml` y `health-monitor.yml`.

## Puesta en marcha (una vez)

1. Requisitos: Docker Engine con el plugin compose, `curl`, `jq` y `git`.
2. Secretos y versiones:
   ```bash
   sudo mkdir -p /opt/workspacemanager && sudo chown $USER /opt/workspacemanager
   cp infra/deploy/.env.example /opt/workspacemanager/.env   # rellenar MSSQL_SA_PASSWORD (≥8, mayús/minús/dígito) y JWT_SECRET (≥32)
   ```
   Para usar otra ruta, crea la variable de repositorio `DEPLOY_DIR`.
3. Runner: *Settings → Actions → Runners → New self-hosted runner* (Linux x64). Al configurarlo hay que añadir la etiqueta `production`:
   ```bash
   ./config.sh --url https://github.com/andres161757/WorkSpaceManager --token <TOKEN> --labels production --unattended
   sudo ./svc.sh install && sudo ./svc.sh start
   ```
   El usuario del runner debe pertenecer al grupo `docker`.

## Seguridad

Este runner tiene acceso a los secretos de producción. Por eso solo lo usan workflows que se lanzan con `push` a `main`, `schedule` o `workflow_dispatch`, y nunca con `pull_request`. En un repo público hay que exigir además aprobación para los workflows de forks (*Settings → Actions → Fork pull request workflows*).
