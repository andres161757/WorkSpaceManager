#!/usr/bin/env bash
# Monitor de producción → ticketing (GitHub Issues). Fuente del MTTR.
#   scripts/health-monitor.sh [minutos=340] [intervalo_s=30]
# Cada INTERVALO segundos comprueba el HEALTHCHECK de cada contenedor del proyecto compose:
#   - FAIL_THRESHOLD comprobaciones seguidas no sano y sin incidente abierto → abre "[INCIDENT] <svc>: caída detectada"
#     (created_at ≈ hora de la alerta)
#   - sano otra vez con incidente auto-detectado abierto → comenta y lo cierra (closed_at = hora de restauración)
# Requiere: GH_TOKEN, API (https://api.github.com/repos/<owner>/<repo>), ENV_FILE, docker, curl, jq.
set -uo pipefail

MINUTES=${1:-340}
INTERVAL=${2:-30}
FAIL_THRESHOLD=${FAIL_THRESHOLD:-2}
SUMMARY=${GITHUB_STEP_SUMMARY:-/dev/null}
SERVICES="booking:booking-service:BOOKING_TAG space-management:space-service:SPACE_TAG identity:identity-service:IDENTITY_TAG audit:audit-service:AUDIT_TAG api-gateway:api-gateway:GATEWAY_TAG"

api() { curl -fsS -H "Authorization: Bearer $GH_TOKEN" -H "Accept: application/vnd.github+json" "$@"; }
now() { date -u +%FT%TZ; }
declare -A FAILS

open_incident() {  # svc container status version
  local body
  body=$(printf '### Servicio afectado\n\n%s\n\n### Versión desplegada que causa el fallo (tag)\n\n%s-v%s\n\n### Impacto y síntomas\n\nContenedor `%s` en estado **%s** durante %s comprobaciones seguidas (alerta del health monitor, %s).\n\n### Resolución\n\npendiente\n' \
    "$1" "$1" "$4" "$2" "$3" "$FAIL_THRESHOLD" "$(now)")
  api -X POST "$API/issues" -d "$(jq -n --arg t "[INCIDENT] $1: caída detectada" --arg b "$body" \
    '{title:$t, body:$b, labels:["incident","severity:critical","auto-detected"]}')" | jq -r .number
}

probe() {
  local changed=false open svc container var version id status issue auto
  open=$(api "$API/issues?labels=incident&state=open&per_page=100") || return 1
  for pair in $SERVICES; do
    IFS=: read -r svc container var <<< "$pair"
    version=$(grep "^$var=" "$ENV_FILE" 2>/dev/null | cut -d= -f2)
    id=$(docker ps -aq --filter "label=com.docker.compose.project=workspacemanager" --filter "label=com.docker.compose.service=$container" | head -1)
    [ -n "$id" ] || continue                                   # no desplegado (o recreándose en un deploy)
    status=$(docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$id" 2>/dev/null || echo missing)
    issue=$(echo "$open" | jq -r --arg p "[INCIDENT] $svc:" '[.[] | select(.title | startswith($p))][0].number // empty')
    auto=$(echo "$open" | jq -r --arg n "${issue:-0}" '.[] | select(.number == ($n|tonumber)) | any(.labels[]; .name == "auto-detected")')
    case "$status" in
      healthy)
        FAILS[$svc]=0
        if [ -n "$issue" ] && [ "$auto" = true ]; then
          api -X POST "$API/issues/$issue/comments" -d "{\"body\":\"✅ $svc $version vuelve a estar *healthy* ($(now)). Cierre automático.\"}" >/dev/null
          api -X PATCH "$API/issues/$issue" -d '{"state":"closed","state_reason":"completed"}' >/dev/null
          echo "$(now) ✅ $svc recuperado → incidente #$issue cerrado" | tee -a "$SUMMARY"; changed=true
        fi ;;
      starting) ;;                                             # arrancando: ni sano ni caído
      *)
        FAILS[$svc]=$(( ${FAILS[$svc]:-0} + 1 ))
        echo "$(now) ⚠️ $svc $status (${FAILS[$svc]}/$FAIL_THRESHOLD)"
        if [ -z "$issue" ] && [ "${FAILS[$svc]}" -ge "$FAIL_THRESHOLD" ]; then
          n=$(open_incident "$svc" "$container" "$status" "$version")
          echo "$(now) 🔥 $svc $status → incidente #$n abierto" | tee -a "$SUMMARY"; changed=true
        fi ;;
    esac
  done
  # recalcular DORA cuando cambia un incidente (los eventos creados con GITHUB_TOKEN no lanzan workflows)
  [ "$changed" = true ] && api -X POST "$API/actions/workflows/dora.yml/dispatches" -d '{"ref":"main"}' >/dev/null || true
}

echo "### 🩺 Health monitor: cada ${INTERVAL}s durante ${MINUTES} min (alerta tras $FAIL_THRESHOLD fallos seguidos)" >> "$SUMMARY"
end=$((SECONDS + MINUTES * 60))
while [ $SECONDS -lt $end ]; do
  probe || echo "$(now) ⚠️ error consultando GitHub, se reintenta"
  sleep "$INTERVAL"
done
