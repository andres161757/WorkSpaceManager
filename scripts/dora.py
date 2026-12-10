#!/usr/bin/env python3
"""Métricas DORA de WorkSpaceManager a partir de GitHub (Deployments API + Issues + PRs) y del git local.

Fuentes (todas las escribe el propio pipeline, ver .github/workflows/deploy.yml y health-monitor.yml):
  * Deployments del environment "production" con payload {service, version, tag, kind} y su status final.
  * Issues con etiqueta "incident" (plantilla .github/ISSUE_TEMPLATE/incident.yml o abiertos por el monitor).
  * PRs asociadas a los commits incluidos en cada tag (primer commit de la PR).

Definiciones:
  Frecuencia de despliegue  despliegues correctos (release/hotfix) en producción por semana y por mes.
  Lead time for changes     para cada commit que entra en una versión desplegada: hora del despliegue correcto
                            − hora del PRIMER commit de su PR (o del propio commit si no hubo PR). Mediana.
  Change failure rate       % de despliegues (release/hotfix) que: acabaron en failure, tienen un incidente que
                            cita su tag, o fueron sustituidos por un rollback o un hotfix.
                            Los incidentes con Resolución "configuración" (causa operativa) no cuentan para el CFR.
  MTTR                      closed_at − created_at de los incidentes (created_at = alerta, closed_at = servicio
                            restaurado). Media y mediana.

Uso: GITHUB_TOKEN=... GITHUB_REPOSITORY=owner/repo scripts/dora.py [--days 30] [--json dora.json] [--dashboard]
Salida: Markdown por stdout; JSON con el detalle en --json; con --dashboard actualiza el issue fijado "DORA metrics".
"""
import argparse
import json
import os
import re
import statistics
import subprocess
import sys
import urllib.request
from datetime import datetime, timedelta, timezone

API = os.environ.get("GITHUB_API_URL", "https://api.github.com")
REPO = os.environ.get("GITHUB_REPOSITORY", "andres161757/WorkSpaceManager")
TOKEN = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN")
SHARED_PATHS = ["libs", "Directory.Build.props", "Directory.Packages.props"]
DASHBOARD_TITLE = "📊 DORA metrics (production)"
TAG_RE = re.compile(r"\b([a-z][a-z-]*-v\d+\.\d+\.\d+)\b")


# ---------------------------------------------------------------- GitHub / git helpers
def gh(path, method="GET", body=None):
    req = urllib.request.Request(
        path if path.startswith("http") else f"{API}/repos/{REPO}{path}",
        method=method,
        data=json.dumps(body).encode() if body is not None else None,
        headers={"Accept": "application/vnd.github+json", "Authorization": f"Bearer {TOKEN}",
                 "X-GitHub-Api-Version": "2022-11-28", "User-Agent": "dora-metrics"},
    )
    with urllib.request.urlopen(req) as r:
        return json.loads(r.read() or "null")


def gh_all(path):
    sep = "&" if "?" in path else "?"
    out, page = [], 1
    while True:
        chunk = gh(f"{path}{sep}per_page=100&page={page}")
        out += chunk
        if len(chunk) < 100:
            return out
        page += 1


def git(*args):
    return subprocess.run(["git", *args], capture_output=True, text=True, check=False).stdout.strip()


def ts(s):
    return datetime.fromisoformat(s.replace("Z", "+00:00"))


def iso(d):
    return d.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def human(td):
    if td is None:
        return "—"
    s = td.total_seconds()
    if s < 3600:
        return f"{s / 60:.0f} min"
    if s < 86400:
        return f"{s / 3600:.1f} h"
    return f"{s / 86400:.1f} días"


def median_td(values):
    return timedelta(seconds=statistics.median(v.total_seconds() for v in values)) if values else None


def mean_td(values):
    return timedelta(seconds=statistics.mean(v.total_seconds() for v in values)) if values else None


# ---------------------------------------------------------------- data collection
def deployments(since):
    result = []
    for d in gh_all("/deployments?environment=production"):
        created = ts(d["created_at"])
        if created < since:
            continue
        payload = d.get("payload") or {}
        if isinstance(payload, str):
            payload = json.loads(payload or "{}")
        statuses = gh(f"/deployments/{d['id']}/statuses?per_page=100")
        final = next((s for s in statuses if s["state"] in ("success", "failure", "error")), None)
        result.append({
            "id": d["id"], "created_at": created, "ref": d["ref"], "sha": d["sha"],
            "service": payload.get("service", "?"), "version": payload.get("version", "?"),
            "tag": payload.get("tag", d["ref"]), "kind": payload.get("kind", "release"),
            "state": final["state"] if final else "in_progress",
            "finished_at": ts(final["created_at"]) if final else None,
            "log_url": final.get("log_url") if final else None,
        })
    return sorted(result, key=lambda x: x["created_at"])


def incidents(since):
    out = []
    for i in gh_all("/issues?labels=incident&state=all"):
        # duplicados / falsas alarmas se cierran como "not planned" y no cuentan
        if "pull_request" in i or ts(i["created_at"]) < since or i.get("state_reason") == "not_planned":
            continue
        body = i.get("body") or ""
        out.append({
            "number": i["number"], "title": i["title"], "url": i["html_url"],
            "created_at": ts(i["created_at"]), "closed_at": ts(i["closed_at"]) if i.get("closed_at") else None,
            "tags": sorted(set(TAG_RE.findall(body + " " + i["title"]))),
            "auto": any(lb["name"] == "auto-detected" for lb in i["labels"]),
            # Resolución "configuración" = causa operativa (infra, caída externa...), no un cambio desplegado
            "resolution": (re.search(r"### Resoluci[oó]n\s+(\S+)", body) or [None, "pendiente"])[1].lower(),
        })
    return out


_pr_first_commit = {}


def first_commit_of(sha):
    """Hora del primer commit de la PR que introdujo `sha` (o la del propio commit)."""
    prs = gh(f"/commits/{sha}/pulls")
    merged = [p for p in prs if p.get("merged_at")]
    if merged:
        n = merged[0]["number"]
        if n not in _pr_first_commit:
            commits = gh_all(f"/pulls/{n}/commits")
            _pr_first_commit[n] = min(ts(c["commit"]["author"]["date"]) for c in commits)
        return _pr_first_commit[n], n
    return datetime.fromtimestamp(int(git("log", "-1", "--format=%at", sha)), timezone.utc), None


def previous_tag(tag):
    component = tag.rsplit("-v", 1)[0]
    tags = git("tag", "--list", f"{component}-v*", "--sort=-v:refname").splitlines()
    return tags[tags.index(tag) + 1] if tag in tags and tags.index(tag) + 1 < len(tags) else None


def changes_in(dep, window_days):
    """Commits que esta versión lleva a producción (excluye los commits de release de release-please)."""
    tag = dep["tag"]
    if not git("rev-parse", "-q", "--verify", f"refs/tags/{tag}"):
        return []
    paths = [f"services/{dep['service']}", *SHARED_PATHS]
    prev = previous_tag(tag)
    rng = [f"{prev}..{tag}"] if prev else [tag, f"--since={window_days} days ago"]
    lines = git("log", "--format=%H%x09%s", *rng, "--", *paths).splitlines()
    return [ln.split("\t", 1)[0] for ln in lines if not re.match(r"chore(\(.*\))?: release", ln.split("\t", 1)[1])]


# ---------------------------------------------------------------- metrics
def level(metric, value):
    if value is None:
        return "—"
    thresholds = {   # (elite, high, medium) — DORA State of DevOps
        "df": (7, 1, 0.25),                       # despliegues/semana: diario+, semanal, mensual
        "lt": (1, 7, 30), "mttr": (1 / 24, 1, 7),  # días
        "cfr": (5, 10, 15),                        # %
    }[metric]
    names = ("🟢 Elite", "🔵 High", "🟡 Medium", "🔴 Low")
    if metric == "df":
        return next((n for n, t in zip(names, thresholds) if value >= t), names[3])
    return next((n for n, t in zip(names, thresholds) if value <= t), names[3])


def compute(days):
    now = datetime.now(timezone.utc)
    since = now - timedelta(days=days)
    deps, incs = deployments(since), incidents(since)
    changes = [d for d in deps if d["kind"] in ("release", "hotfix")]
    ok = [d for d in changes if d["state"] == "success"]

    # --- Change failure rate
    for d in changes:
        d["failed_reason"] = None
        # Un incidente culpa al último despliegue de ese tag ANTERIOR a la alerta, no a los redespliegues que lo arreglan
        culprit = [i for i in incs if d["tag"] in i["tags"] and d["created_at"] <= i["created_at"]
                   and not i["resolution"].startswith("configuraci")]
        if d["state"] in ("failure", "error"):
            d["failed_reason"] = "deploy failure"
        elif culprit:
            later = [x for x in changes if x["tag"] == d["tag"] and d["created_at"] < x["created_at"] <= culprit[0]["created_at"]]
            if not later:
                d["failed_reason"] = f"incidente #{culprit[0]['number']}"
    for d in deps:   # un rollback o un hotfix señala como fallido el último despliegue correcto del servicio
        if d["kind"] in ("rollback", "hotfix"):
            prev = [p for p in changes if p["service"] == d["service"] and p["created_at"] < d["created_at"]
                    and p["state"] == "success" and p is not d]
            if prev and not prev[-1]["failed_reason"]:
                prev[-1]["failed_reason"] = f"{d['kind']} → {d['tag']}"
    failed = [d for d in changes if d["failed_reason"]]
    cfr = 100 * len(failed) / len(changes) if changes else None

    # --- Lead time for changes
    lead = []
    for d in ok:
        for sha in changes_in(d, days):
            first, pr = first_commit_of(sha)
            lt = d["finished_at"] - first
            lead.append({"deployment": d["id"], "service": d["service"], "tag": d["tag"], "sha": sha[:7],
                         "pr": pr, "first_commit": iso(first), "deployed": iso(d["finished_at"]),
                         "lead_time_h": round(lt.total_seconds() / 3600, 2), "_td": lt})
    lt_median = median_td([x["_td"] for x in lead])

    # --- MTTR
    closed = [i for i in incs if i["closed_at"]]
    rec = [i["closed_at"] - i["created_at"] for i in closed]
    mttr_mean, mttr_median = mean_td(rec), median_td(rec)

    weeks = max(days / 7, 1)
    df_week = len(ok) / weeks
    per_service = {}
    for d in changes:
        s = per_service.setdefault(d["service"], {"deployments": 0, "ok": 0, "failed": 0, "lead_times_h": []})
        s["deployments"] += 1
        s["ok"] += d["state"] == "success"
        s["failed"] += bool(d["failed_reason"])
    for x in lead:
        per_service.setdefault(x["service"], {"deployments": 0, "ok": 0, "failed": 0, "lead_times_h": []})["lead_times_h"].append(x["lead_time_h"])

    return {
        "generated_at": iso(now), "window_days": days, "since": iso(since),
        "deployment_frequency": {"successful": len(ok), "per_week": round(df_week, 2),
                                 "per_month": round(len(ok) / max(days / 30, 1), 2),
                                 "rollbacks": sum(d["kind"] == "rollback" for d in deps), "level": level("df", df_week)},
        "lead_time": {"median_h": round(lt_median.total_seconds() / 3600, 2) if lt_median else None,
                      "changes": len(lead), "level": level("lt", lt_median.total_seconds() / 86400 if lt_median else None)},
        "change_failure_rate": {"percent": round(cfr, 1) if cfr is not None else None, "failed": len(failed),
                                "total": len(changes), "level": level("cfr", cfr)},
        "mttr": {"mean_h": round(mttr_mean.total_seconds() / 3600, 2) if mttr_mean else None,
                 "median_h": round(mttr_median.total_seconds() / 3600, 2) if mttr_median else None,
                 "incidents": len(incs), "resolved": len(closed), "open": len(incs) - len(closed),
                 "level": level("mttr", mttr_median.total_seconds() / 86400 if mttr_median else None)},
        "per_service": per_service,
        "deployments": [{k: (iso(v) if isinstance(v, datetime) else v) for k, v in d.items()} for d in deps],
        "lead_time_detail": [{k: v for k, v in x.items() if k != "_td"} for x in lead],
        "incidents": [{k: (iso(v) if isinstance(v, datetime) else v) for k, v in i.items()} for i in incs],
        "_display": {"lt": human(lt_median), "mttr_mean": human(mttr_mean), "mttr_median": human(mttr_median)},
    }


def markdown(m):
    df, lt, cfr, mt, disp = m["deployment_frequency"], m["lead_time"], m["change_failure_rate"], m["mttr"], m["_display"]
    out = [f"## 📊 Métricas DORA — producción, últimos {m['window_days']} días",
           f"_Generado {m['generated_at']} · desde {m['since']}_", "",
           "| Métrica | Valor | Detalle | Nivel DORA |", "|---|---|---|---|",
           f"| **Frecuencia de despliegue** | {df['per_week']}/semana · {df['per_month']}/mes | {df['successful']} despliegues correctos, {df['rollbacks']} rollbacks | {df['level']} |",
           f"| **Lead time for changes** | {disp['lt']} (mediana) | {lt['changes']} cambios (primer commit → producción) | {lt['level']} |",
           f"| **Change failure rate** | {cfr['percent'] if cfr['percent'] is not None else '—'} % | {cfr['failed']} de {cfr['total']} despliegues | {cfr['level']} |",
           f"| **MTTR** | {disp['mttr_median']} (mediana) · {disp['mttr_mean']} (media) | {mt['resolved']} resueltos, {mt['open']} abiertos | {mt['level']} |",
           "", "### Por servicio", "", "| Servicio | Despliegues | Correctos | Fallidos | Lead time mediano |", "|---|---:|---:|---:|---:|"]
    for s, v in sorted(m["per_service"].items()):
        ltm = f"{statistics.median(v['lead_times_h']):.1f} h" if v["lead_times_h"] else "—"
        out.append(f"| `{s}` | {v['deployments']} | {v['ok']} | {v['failed']} | {ltm} |")
    out += ["", "<details><summary>Despliegues</summary>", "", "| Fecha | Servicio | Tag | Tipo | Estado | Fallo |", "|---|---|---|---|---|---|"]
    for d in reversed(m["deployments"]):
        log = f"[{d['state']}]({d['log_url']})" if d.get("log_url") else d["state"]
        out.append(f"| {d['created_at']} | {d['service']} | `{d['tag']}` | {d['kind']} | {log} | {d.get('failed_reason') or ''} |")
    out += ["", "</details>", "", "<details><summary>Incidentes</summary>", "", "| # | Título | Abierto (alerta) | Cerrado (restaurado) | Tiempo |", "|---|---|---|---|---|"]
    for i in m["incidents"]:
        dur = human(ts(i["closed_at"]) - ts(i["created_at"])) if i["closed_at"] else "abierto"
        out.append(f"| [#{i['number']}]({i['url']}) | {i['title']} | {i['created_at']} | {i['closed_at'] or '—'} | {dur} |")
    out += ["", "</details>", "", "<details><summary>Lead time por cambio</summary>", "", "| Tag | Commit | PR | Primer commit | Desplegado | Horas |", "|---|---|---|---|---|---:|"]
    for x in m["lead_time_detail"]:
        pr = f"#{x['pr']}" if x["pr"] else "—"
        out.append(f"| `{x['tag']}` | {x['sha']} | {pr} | {x['first_commit']} | {x['deployed']} | {x['lead_time_h']} |")
    out += ["", "</details>"]
    return "\n".join(out)


def update_dashboard(md):
    issues = gh(f"/issues?labels=dora&state=open&per_page=10")
    body = md + "\n\n> Actualizado automáticamente por `.github/workflows/dora.yml`."
    if issues:
        gh(f"/issues/{issues[0]['number']}", "PATCH", {"body": body})
    else:
        gh("/issues", "POST", {"title": DASHBOARD_TITLE, "body": body, "labels": ["dora"]})


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--days", type=int, default=30)
    ap.add_argument("--json", default="dora.json")
    ap.add_argument("--dashboard", action="store_true")
    a = ap.parse_args()
    if not TOKEN:
        sys.exit("Falta GITHUB_TOKEN")
    m = compute(a.days)
    md = markdown(m)
    m.pop("_display")
    with open(a.json, "w") as f:
        json.dump(m, f, indent=2, ensure_ascii=False)
    print(md)
    if a.dashboard:
        update_dashboard(md)


if __name__ == "__main__":
    main()
