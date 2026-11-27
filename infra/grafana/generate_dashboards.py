#!/usr/bin/env python3
"""Generates the Grafana dashboards (infra/grafana/dashboards/**) from one template, so the six per-service RED dashboards
cannot drift apart, and so a change to what "RED" means is made once.

    python infra/grafana/generate_dashboards.py

The generated JSON is committed (Grafana loads it as-is, nothing needs Python at run time); this script is the source.

RED method, per service:
  Rate      requests per second
  Errors    the share of requests that failed (5xx), and the rate of client errors (4xx) separately: a 4xx is the
            caller's mistake, a 5xx is ours
  Duration  p50 / p95 / p99 latency from the request-duration histogram

Health probes and the metrics scrape itself are excluded: a dashboard that counts its own scrapes and the orchestrator's
health checks shows an idle service as busy and drowns out real traffic.
"""
import json
import os

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "dashboards")
DS = {"type": "prometheus", "uid": "prometheus"}

SERVICES = [
    ("identity-service", "Identity"),
    ("wallet-service", "Wallet"),
    ("payment-service", "Payment"),
    ("notification-service", "Notification"),
    ("audit-service", "Audit"),
    ("gateway", "Gateway"),
]

# The metric every RED panel is built on (OpenTelemetry ASP.NET Core instrumentation).
DURATION = "http_server_request_duration_seconds"
NOT_PROBES = 'http_route!~"/health.*|/metrics"'


def selector(job, extra=""):
    inner = f'job="{job}",{NOT_PROBES}' + (f",{extra}" if extra else "")
    return "{" + inner + "}"


def target(expr, legend="", ref="A", instant=False):
    t = {"datasource": DS, "expr": expr, "legendFormat": legend, "refId": ref}
    if instant:
        t["instant"] = True
    return t


def stat(pid, title, expr, x, y, w=6, h=4, unit="short", thresholds=None, decimals=None, description=""):
    steps = thresholds or [{"color": "green", "value": None}]
    return {
        "id": pid, "type": "stat", "title": title, "description": description, "datasource": DS,
        "gridPos": {"x": x, "y": y, "w": w, "h": h},
        "targets": [target(expr)],
        "fieldConfig": {"defaults": {"unit": unit, "decimals": decimals, "noValue": "no traffic",
                                     "thresholds": {"mode": "absolute", "steps": steps}}, "overrides": []},
        "options": {"reduceOptions": {"calcs": ["lastNotNull"], "fields": "", "values": False},
                    "colorMode": "value", "graphMode": "area", "textMode": "auto"},
    }


def timeseries(pid, title, targets, x, y, w=12, h=8, unit="short", stack=False, description="", min_zero=True):
    custom = {"drawStyle": "line", "lineWidth": 1, "fillOpacity": 12 if not stack else 40, "showPoints": "never",
              "spanNulls": False}
    if stack:
        custom["stacking"] = {"mode": "normal", "group": "A"}
    defaults = {"unit": unit, "custom": custom}
    if min_zero:
        defaults["min"] = 0
    return {
        "id": pid, "type": "timeseries", "title": title, "description": description, "datasource": DS,
        "gridPos": {"x": x, "y": y, "w": w, "h": h},
        "targets": targets,
        "fieldConfig": {"defaults": defaults, "overrides": []},
        "options": {"legend": {"displayMode": "table", "placement": "bottom", "calcs": ["mean", "max"]},
                    "tooltip": {"mode": "multi", "sort": "desc"}},
    }


def row(pid, title, y):
    return {"id": pid, "type": "row", "title": title, "collapsed": False, "gridPos": {"x": 0, "y": y, "w": 24, "h": 1}}


def quantile(q, job):
    return (f'histogram_quantile({q}, sum by (le) (rate({DURATION}_bucket{selector(job)}[$__rate_interval])))')


def service_dashboard(job, title):
    total = f"rate({DURATION}_count{selector(job)}[$__rate_interval])"
    s2xx = selector(job, 'http_response_status_code=~"2.."')
    s4xx = selector(job, 'http_response_status_code=~"4.."')
    s5xx = selector(job, 'http_response_status_code=~"5.."')
    five_xx = f"rate({DURATION}_count{s5xx}[$__rate_interval])"
    four_xx = f"rate({DURATION}_count{s4xx}[$__rate_interval])"
    two_xx = f"rate({DURATION}_count{s2xx}[$__rate_interval])"

    slow = [{"color": "green", "value": None}, {"color": "orange", "value": 0.5}, {"color": "red", "value": 1}]
    errs = [{"color": "green", "value": None}, {"color": "orange", "value": 0.01}, {"color": "red", "value": 0.05}]

    panels = [
        row(1, "Rate, Errors, Duration", 0),
        stat(2, "Rate", f"sum({total})", 0, 1, unit="reqps", decimals=2,
             description="Requests per second, excluding health probes and the metrics scrape."),
        stat(3, "Errors (5xx share)", f"(sum({five_xx}) or vector(0)) / sum({total})", 6, 1, unit="percentunit",
             decimals=2, thresholds=errs, description="Share of requests answered with a 5xx - our failures, not the caller's."),
        stat(4, "Duration p95", quantile(0.95, job), 12, 1, unit="s", decimals=3, thresholds=slow,
             description="95% of requests are answered at least this fast."),
        stat(5, "In flight", f'sum(http_server_active_requests{{job="{job}"}})', 18, 1, unit="short",
             description="Requests being handled right now."),

        timeseries(6, "Rate by route", [target(
            f"sum by (http_route) ({total})", "{{http_route}}")], 0, 5, unit="reqps",
            description="Requests per second per route template (routes, not raw URLs, so ids do not explode the series)."),
        timeseries(7, "Rate by status class", [
            target(f"sum({two_xx}) or vector(0)", "2xx", "A"),
            target(f"sum({four_xx}) or vector(0)", "4xx", "B"),
            target(f"sum({five_xx}) or vector(0)", "5xx", "C"),
        ], 12, 5, unit="reqps", stack=True,
            description="4xx are the caller's mistakes (validation, auth, not found); 5xx are the service's failures."),

        timeseries(8, "Errors: 5xx per second by route", [target(
            f"sum by (http_route, http_response_status_code) ({five_xx})", "{{http_route}} {{http_response_status_code}}")],
            0, 13, unit="reqps", description="Where the failures are. Empty is the goal."),
        timeseries(9, "Duration: p50 / p95 / p99", [
            target(quantile(0.5, job), "p50", "A"),
            target(quantile(0.95, job), "p95", "B"),
            target(quantile(0.99, job), "p99", "C"),
        ], 12, 13, unit="s", description="Latency percentiles from the request-duration histogram."),

        row(10, "Saturation hints", 21),
        timeseries(11, "Thread pool queue length", [target(
            f'process_runtime_dotnet_thread_pool_queue_length{{job="{job}"}}', "queued work items")],
            0, 22, w=8, h=7, description="Work waiting for a thread. Sustained non-zero means the service is starved of threads."),
        timeseries(12, "Open connections (Kestrel)", [target(
            f'kestrel_active_connections{{job="{job}"}}', "connections")], 8, 22, w=8, h=7),
        timeseries(13, "Process memory", [target(
            f'process_runtime_dotnet_gc_objects_size_bytes{{job="{job}"}}', "managed heap")],
            16, 22, w=8, h=7, unit="bytes"),
    ]
    return {
        "uid": f"red-{job}", "title": f"{title} - RED", "tags": ["payment-platform", "red", job],
        "timezone": "browser", "schemaVersion": 39, "version": 1, "editable": False,
        "refresh": "30s", "time": {"from": "now-1h", "to": "now"},
        "links": [{"title": "Platform overview", "type": "link", "url": "/d/platform-overview", "icon": "dashboard"}],
        "panels": panels,
    }


def write(folder, name, dashboard):
    path = os.path.join(OUT, folder)
    os.makedirs(path, exist_ok=True)
    with open(os.path.join(path, name), "w", encoding="utf-8", newline="\n") as handle:
        json.dump(dashboard, handle, indent=2, sort_keys=True)
        handle.write("\n")


if __name__ == "__main__":
    for job, title in SERVICES:
        write("Services", f"{job}.json", service_dashboard(job, title))
    print(f"wrote {len(SERVICES)} service dashboards to {OUT}")
