#!/usr/bin/env bash
# Code churn: líneas añadidas + eliminadas.
#   - del cambio actual (BASE..HEAD), agregado por entregable
#   - de los últimos N días por fichero (hotspots: código que cambia mucho = riesgo)
# Uso: scripts/churn.sh <base-ref> [días=30]   → Markdown por stdout, JSON en churn.json
set -euo pipefail
BASE=${1:?base ref}
DAYS=${2:-30}

component() {
  case "$1" in
    services/*) echo "$1" | cut -d/ -f1-2 ;;
    libs/*|apps/*) echo "$1" | cut -d/ -f1-2 ;;
    .github/*) echo ".github" ;;
    *) echo "$1" | cut -d/ -f1 ;;
  esac
}

declare -A ADD DEL FILES
while IFS=$'\t' read -r a d f; do
  [ "$a" = "-" ] && continue   # binarios
  c=$(component "$f")
  ADD[$c]=$(( ${ADD[$c]:-0} + a )); DEL[$c]=$(( ${DEL[$c]:-0} + d )); FILES[$c]=$(( ${FILES[$c]:-0} + 1 ))
done < <(git diff --numstat -M "$BASE"...HEAD)

total_a=0; total_d=0
echo "### 🔁 Code churn del cambio (\`$(git rev-parse --short "$BASE")...$(git rev-parse --short HEAD)\`)"
echo
echo "| Entregable | Ficheros | + | − | Churn |"
echo "|---|---:|---:|---:|---:|"
json_components="["
for c in $(printf '%s\n' "${!ADD[@]}" | sort); do
  ch=$(( ADD[$c] + DEL[$c] )); total_a=$(( total_a + ADD[$c] )); total_d=$(( total_d + DEL[$c] ))
  echo "| \`$c\` | ${FILES[$c]} | ${ADD[$c]} | ${DEL[$c]} | **$ch** |"
  json_components+="{\"component\":\"$c\",\"files\":${FILES[$c]},\"added\":${ADD[$c]},\"deleted\":${DEL[$c]}},"
done
json_components="${json_components%,}]"
echo "| **Total** | | $total_a | $total_d | **$(( total_a + total_d ))** |"
echo
echo "#### Hotspots últimos $DAYS días (top 10 ficheros por churn)"
echo
echo "| Fichero | Commits | Churn |"
echo "|---|---:|---:|"
git log --since="$DAYS days ago" --numstat --format='--%H' -- ':!docs/legacy' ':!*.sql' \
  | awk -F'\t' '/^--/{next} NF==3 && $1!="-" {c[$3]+=$1+$2; n[$3]++} END{for(f in c) printf "%d\t%d\t%s\n", c[f], n[f], f}' \
  | sort -rn | head -10 | awk -F'\t' '{printf "| `%s` | %d | %d |\n", $3, $2, $1}'

cat > churn.json <<JSON
{"base":"$(git rev-parse "$BASE")","head":"$(git rev-parse HEAD)","added":$total_a,"deleted":$total_d,"churn":$(( total_a + total_d )),"components":$json_components}
JSON
