#!/usr/bin/env bash
# Builds the Logto connector config with the templates in App/Templates/Logto.
# Usage: email-templates.sh connector.json > patch.json
# connector.json is GET /api/connectors/<id>. The output is the PATCH body:
# the same config with only `templates` replaced.
set -euo pipefail

connector="$1"
dir="$(cd "$(dirname "$0")/../../App/Templates/Logto" && pwd)"

templates='[]'
while IFS=$'\t' read -r usage subject; do
  templates="$(jq --arg u "$usage" --arg s "$subject" --rawfile c "$dir/$usage.html" \
    '. + [{usageType: $u, subject: $s, content: $c}]' <<<"$templates")"
done < <(jq -r '.[] | [.usageType, .subject] | @tsv' "$dir/subjects.json")

jq --argjson t "$templates" '{config: (.config | .templates = $t)}' "$connector"
