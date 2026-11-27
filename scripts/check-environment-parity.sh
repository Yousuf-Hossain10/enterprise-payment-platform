#!/usr/bin/env bash
# Turns the environment rule into a test: dev, staging and prod may differ ONLY in image tag, resource limits, log level,
# log rotation and published ports - never in which services or networks exist, how they are wired, or anything else.
#
# For each environment it renders the fully merged configuration (`docker compose config`), blanks out exactly the
# fields allowed to differ, and requires everything left to be identical across environments. A new override that
# changes a health check, adds a service, drops a dependency or moves a service to another network fails this check.
#
#   scripts/check-environment-parity.sh
#
# Masked (allowed to differ):  image tag (the repository part must still match) | deploy.resources | logging |
#                              ports | environment keys that start with Serilog__ (log level)
# Needs Python 3 (`python3`, `python` or `py`, whichever works).
#
# To prove the check can fail, PARITY_PROD_EXTRA=<compose file> merges one more file into prod only:
#   PARITY_PROD_EXTRA=/tmp/bad.yml scripts/check-environment-parity.sh   # must exit non-zero for a topology change
set -euo pipefail
cd "$(dirname "$0")/.."

# First interpreter that actually runs (on Windows `python3` can be a Microsoft Store stub that only prints an install hint).
PY=""
for candidate in python3 python py; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import sys; sys.exit(0 if sys.version_info[0] == 3 else 1)' >/dev/null 2>&1; then PY="$candidate"; break; fi
done
[ -n "$PY" ] || { echo "python3 is required" >&2; exit 2; }

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

# A real tag for staging/prod (they refuse to render without one); it is masked below.
export IMAGE_TAG="parity-check"
# Ignore any COMPOSE_FILE in .env: this check chooses the files itself.
unset COMPOSE_FILE

for env in dev staging prod; do
  files=(-f docker-compose.yml -f "deploy/compose/$env.yml")
  if [ "$env" = prod ] && [ -n "${PARITY_PROD_EXTRA:-}" ]; then files+=(-f "$PARITY_PROD_EXTRA"); fi
  docker compose "${files[@]}" config --format json > "$tmp/$env.json"
done

"$PY" - "$tmp" <<'PYEOF'
import json
import sys

tmp = sys.argv[1]
ENVS = ['dev', 'staging', 'prod']
ALLOWED = ['image tag', 'deploy.resources', 'logging', 'ports', 'environment Serilog__*']


def normalise(config):
    """The config with every field that may differ between environments removed."""
    config = json.loads(json.dumps(config))  # deep copy
    config.pop('name', None)
    for service in config.get('services', {}).values():
        if 'image' in service:
            # keep the repository, drop the tag
            service['image'] = service['image'].rsplit(':', 1)[0]
        service.pop('ports', None)
        service.pop('logging', None)
        deploy = service.get('deploy')
        if deploy:
            deploy.pop('resources', None)
            if not deploy:
                service.pop('deploy')
        environment = service.get('environment')
        if environment:
            for key in [k for k in environment if k.startswith('Serilog__')]:
                del environment[key]
    return config


def flatten(value, prefix=''):
    """Flatten nested config into {path: value} so differences can be reported precisely."""
    out = {}
    if isinstance(value, dict):
        for key, item in value.items():
            out.update(flatten(item, f'{prefix}.{key}' if prefix else key))
    elif isinstance(value, list):
        out[prefix] = json.dumps(value, sort_keys=True)
    else:
        out[prefix] = json.dumps(value)
    return out


configs = {}
for env in ENVS:
    with open(f'{tmp}/{env}.json', encoding='utf-8') as handle:
        configs[env] = normalise(json.load(handle))

failed = False
print('services and networks per environment:')
for env in ENVS:
    services = sorted(configs[env].get('services', {}))
    networks = sorted(configs[env].get('networks', {}))
    print(f'  {env:8} {len(services)} services, {len(networks)} networks')

base = flatten(configs['dev'])
for env in ENVS[1:]:
    other = flatten(configs[env])
    keys = sorted(set(base) | set(other))
    differences = [k for k in keys if base.get(k) != other.get(k)]
    if differences:
        failed = True
        print(f'\nFAIL  {env} differs from dev in more than ({", ".join(ALLOWED)}):')
        for key in differences[:25]:
            print(f'        {key}: dev={base.get(key, "<absent>")}  {env}={other.get(key, "<absent>")}')
        if len(differences) > 25:
            print(f'        ... and {len(differences) - 25} more')
    else:
        print(f'  ok    {env} is identical to dev apart from: {", ".join(ALLOWED)}')

print()
print('PARITY FAILED' if failed else 'PARITY OK')
sys.exit(1 if failed else 0)
PYEOF
