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


LOKI = {"type": "loki", "uid": "loki"}


def logs_panel(pid, title, expr, x, y, w=24, h=9, description=""):
    return {
        "id": pid, "type": "logs", "title": title, "description": description, "datasource": LOKI,
        "gridPos": {"x": x, "y": y, "w": w, "h": h},
        "targets": [{"datasource": LOKI, "expr": expr, "refId": "A", "queryType": "range"}],
        "options": {"showTime": True, "wrapLogMessage": True, "sortOrder": "Descending", "enableLogDetails": True,
                    "prettifyLogMessage": False, "dedupStrategy": "none"},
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

        row(14, "Recent warnings and errors (Loki)", 29),
        logs_panel(15, "Warnings, errors and fatals", '{compose_service="' + job + '"} | json | Level=~"Warning|Error|Fatal"', 0, 30,
                   description="Structured log lines at Warning or above. Open a line and copy its CorrelationId into Explore to follow the request through every service."),
    ]
    return {
        "uid": f"red-{job}", "title": f"{title} - RED", "tags": ["payment-platform", "red", job],
        "timezone": "browser", "schemaVersion": 39, "version": 1, "editable": False,
        "refresh": "30s", "time": {"from": "now-1h", "to": "now"},
        "links": [{"title": "Platform overview", "type": "link", "url": "/d/platform-overview", "icon": "dashboard"}],
        "panels": panels,
    }


ALL_JOBS = "|".join(job for job, _ in SERVICES)


def platform_dashboard():
    """One screen for 'is the platform healthy, and if not, where': user-facing RED at the gateway, the same three signals
    per service, the message broker, and database connection-pool saturation."""
    all_sel = '{job=~"' + ALL_JOBS + '",' + NOT_PROBES + "}"
    gw = selector("gateway")
    gw5 = selector("gateway", 'http_response_status_code=~"5.."')
    five = '{job=~"' + ALL_JOBS + '",' + NOT_PROBES + ',http_response_status_code=~"5.."}'

    slow = [{"color": "green", "value": None}, {"color": "orange", "value": 0.5}, {"color": "red", "value": 1}]
    errs = [{"color": "green", "value": None}, {"color": "orange", "value": 0.01}, {"color": "red", "value": 0.05}]
    bad_if_any = [{"color": "green", "value": None}, {"color": "red", "value": 1}]
    sat = [{"color": "green", "value": None}, {"color": "orange", "value": 0.7}, {"color": "red", "value": 0.9}]

    panels = [
        row(1, "What users experience (requests through the gateway)", 0),
        stat(2, "Rate", f"sum(rate({DURATION}_count{gw}[$__rate_interval]))", 0, 1, w=5, unit="reqps", decimals=2),
        stat(3, "Errors (5xx share)", f"(sum(rate({DURATION}_count{gw5}[$__rate_interval])) or vector(0)) / sum(rate({DURATION}_count{gw}[$__rate_interval]))",
             5, 1, w=5, unit="percentunit", decimals=2, thresholds=errs),
        stat(4, "Duration p95", quantile(0.95, "gateway"), 10, 1, w=5, unit="s", decimals=3, thresholds=slow),
        stat(5, "Dead-lettered messages", 'sum(rabbitmq_detailed_queue_messages{queue=~".+[.]dlq"}) or vector(0)', 15, 1, w=5,
             thresholds=bad_if_any, description="Events that failed every retry. Anything above 0 is a lost or stuck business event."),
        stat(6, "Scrape targets up", "sum(up) / count(up)", 20, 1, w=4, unit="percentunit", decimals=0,
             thresholds=[{"color": "red", "value": None}, {"color": "green", "value": 1}],
             description="Share of Prometheus targets answering. Below 100% means a dashboard below may be missing data."),

        row(7, "Each service (internal hops included)", 5),
        timeseries(8, "Rate by service", [target(f"sum by (job) (rate({DURATION}_count{all_sel}[$__rate_interval]))", "{{job}}")],
                   0, 6, w=8, unit="reqps"),
        timeseries(9, "5xx share by service", [target(
            f"(sum by (job) (rate({DURATION}_count{five}[$__rate_interval])) or (0 * sum by (job) (rate({DURATION}_count{all_sel}[$__rate_interval])))) / sum by (job) (rate({DURATION}_count{all_sel}[$__rate_interval]))",
            "{{job}}")], 8, 6, w=8, unit="percentunit", description="Which service the failures come from."),
        timeseries(10, "Duration p95 by service", [target(
            f"histogram_quantile(0.95, sum by (le, job) (rate({DURATION}_bucket{all_sel}[$__rate_interval])))", "{{job}}")],
            16, 6, w=8, unit="s"),

        row(11, "Messaging (RabbitMQ)", 14),
        timeseries(12, "Queue depth (ready)", [target("rabbitmq_detailed_queue_messages_ready", "{{queue}}")], 0, 15, w=8,
                   description="Messages waiting for a consumer. Growing means consumers are slow or down."),
        timeseries(13, "Unacknowledged (being processed)", [target("rabbitmq_detailed_queue_messages_unacked", "{{queue}}")], 8, 15, w=8),
        timeseries(14, "Consumers per queue", [target("rabbitmq_detailed_queue_consumers", "{{queue}}")], 16, 15, w=8,
                   description="A queue with 0 consumers is not being drained."),

        row(15, "Database connection pools (Npgsql)", 23),
        timeseries(16, "Pool utilisation", [target(
            'sum by (job) (db_client_connections_usage{state="used"}) / sum by (job) (db_client_connections_max)', "{{job}}")],
            0, 24, w=8, unit="percentunit", description="Connections in use / pool maximum. Near 100% and requests start waiting, then timing out."),
        timeseries(17, "Connections in use and idle", [
            target('sum by (job) (db_client_connections_usage{state="used"})', "{{job}} used", "A"),
            target('sum by (job) (db_client_connections_usage{state="idle"})', "{{job}} idle", "B")], 8, 24, w=8),
        timeseries(18, "Database command duration p95", [target(
            "histogram_quantile(0.95, sum by (le, job) (rate(db_client_commands_duration_seconds_bucket[$__rate_interval])))", "{{job}}")],
            16, 24, w=8, unit="s"),

        row(19, "Process saturation", 32),
        timeseries(20, "Thread pool queue length", [target("process_runtime_dotnet_thread_pool_queue_length", "{{job}}")], 0, 33, w=12),
        timeseries(21, "In-flight requests", [target("sum by (job) (http_server_active_requests)", "{{job}}")], 12, 33, w=12),

        row(22, "Recent warnings and errors across the platform (Loki)", 41),
        logs_panel(23, "Warnings, errors and fatals - all services",
                   '{compose_project="payment-platform", compose_service=~"' + ALL_JOBS + '"} | json | Level=~"Warning|Error|Fatal"', 0, 42,
                   description="Copy a CorrelationId from a line into Explore: {compose_project=\"payment-platform\"} |= \"<id>\" to see the whole request."),
    ]
    # pool utilisation panel gets amber/red bands so "near the limit" is visible without reading numbers
    panels[15]["fieldConfig"]["defaults"]["thresholds"] = {"mode": "absolute", "steps": sat}
    panels[15]["fieldConfig"]["defaults"]["custom"]["thresholdsStyle"] = {"mode": "line"}
    panels[15]["fieldConfig"]["defaults"]["max"] = 1
    return {
        "uid": "platform-overview", "title": "Platform overview", "tags": ["payment-platform", "overview"],
        "timezone": "browser", "schemaVersion": 39, "version": 1, "editable": False,
        "refresh": "30s", "time": {"from": "now-1h", "to": "now"},
        "links": [{"title": "Service dashboards", "type": "dashboards", "tags": ["red"], "asDropdown": True,
                   "includeVars": False, "keepTime": True}],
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
    write("Platform", "platform-overview.json", platform_dashboard())
    print(f"wrote {len(SERVICES)} service dashboards and the platform overview to {OUT}")
