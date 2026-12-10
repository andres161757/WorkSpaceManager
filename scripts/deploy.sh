#!/usr/bin/env bash
# Despliega UN servicio en el entorno de producción (docker compose del laboratorio) con rollback automático.
#   scripts/deploy.sh <servicio> <versión>
# - La versión de cada servicio vive en $DEPLOY_DIR/.env (BOOKING_TAG=1.2.0 ...), junto con los secretos,
#   que nunca salen del servidor. Desplegar = cambiar esa línea + recrear solo ese contenedor.
# - Tras el despliegue espera a que el HEALTHCHECK del contenedor esté "healthy". Si no lo está en
#   $HEALTH_TIMEOUT segundos, vuelve a la versión anterior.
# Códigos de salida: 0 desplegado y sano · 2 fallo con rollback correcto · 3 fallo y rollback también fallido
# Escribe en $GITHUB_OUTPUT (si existe): previous, result, failed_at, restored_at
set -uo pipefail

SERVICE=${1:?servicio}
VERSION=${2:?versión}
DEPLOY_DIR=${DEPLOY_DIR:-/opt/workspacemanager}
HEALTH_TIMEOUT=${HEALTH_TIMEOUT:-240}
REPO_ROOT=$(cd "$(dirname "$0")/.." && pwd)
ENV_FILE="$DEPLOY_DIR/.env"
OUT=${GITHUB_OUTPUT:-/dev/null}

case "$SERVICE" in
  booking)          SVC=booking-service  VAR=BOOKING_TAG ;;
  space-management) SVC=space-service    VAR=SPACE_TAG ;;
  identity)         SVC=identity-service VAR=IDENTITY_TAG ;;
  audit)            SVC=audit-service    VAR=AUDIT_TAG ;;
  api-gateway)      SVC=api-gateway      VAR=GATEWAY_TAG ;;
  *) echo "::error::Servicio desconocido: $SERVICE"; exit 1 ;;
esac

[ -f "$ENV_FILE" ] || { echo "::error::No existe $ENV_FILE (copia infra/deploy/.env.example y rellena los secretos)"; exit 1; }

compose() { docker compose -p workspacemanager -f "$REPO_ROOT/infra/deploy/docker-compose.yml" --env-file "$ENV_FILE" "$@"; }
now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
set_tag() {
  if grep -q "^$VAR=" "$ENV_FILE"; then sed -i "s|^$VAR=.*|$VAR=$1|" "$ENV_FILE"; else echo "$VAR=$1" >> "$ENV_FILE"; fi
}
wait_healthy() {
  local id status deadline=$((SECONDS + HEALTH_TIMEOUT))
  while [ $SECONDS -lt $deadline ]; do
    id=$(compose ps -q "$SVC")
    status=$( [ -n "$id" ] && docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$id" 2>/dev/null || echo missing)
    echo "  $SVC: $status"
    [ "$status" = "healthy" ] && return 0
    [ "$status" = "exited" ] && return 1
    sleep 5
  done
  return 1
}
release() {
  set_tag "$1"
  compose pull -q "$SVC" && compose up -d --no-deps "$SVC"
}

PREVIOUS=$(grep "^$VAR=" "$ENV_FILE" | cut -d= -f2)
echo "previous=$PREVIOUS" >> "$OUT"
echo "▶ $SERVICE: ${PREVIOUS:-<ninguna>} → $VERSION"

# Infraestructura base (idempotente): BD + inicialización del esquema
compose up -d --wait sqlserver
compose up db-init --exit-code-from db-init >/dev/null || { echo "::error::Falló la inicialización de la BD"; compose logs --tail 20 db-init | grep -v "upgrade step"; exit 1; }

if release "$VERSION" && wait_healthy; then
  echo "result=success" >> "$OUT"
  echo "✅ $SERVICE $VERSION desplegado y sano"
  exit 0
fi

echo "failed_at=$(now)" >> "$OUT"
echo "::error::$SERVICE $VERSION no está sano tras ${HEALTH_TIMEOUT}s"
compose logs --tail 60 "$SVC" || true

if [ -z "$PREVIOUS" ] || [ "$PREVIOUS" = "$VERSION" ]; then
  echo "result=failure" >> "$OUT"; exit 3
fi
echo "↩ Rollback a $PREVIOUS"
if release "$PREVIOUS" && wait_healthy; then
  echo "restored_at=$(now)" >> "$OUT"
  echo "result=rolled_back" >> "$OUT"
  exit 2
fi
echo "result=failure" >> "$OUT"
exit 3
