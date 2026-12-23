#!/usr/bin/env bash
# Builds the Logto connector config with the templates in App/Templates/Logto.
# Usage: email-templates.sh <landscape> connector.json > patch.json
# connector.json is GET /api/connectors/<id>. The output is the PATCH body:
# the same config with only `templates` replaced. {{assetBase}} becomes the
# landscape's argon email images; Logto fills in {{code}}.
set -euo pipefail

landscape="$1"
connector="$2"
dir="$(cd "$(dirname "$0")/../../App/Templates/Logto" && pwd)"

case "$landscape" in
pichu) asset_base='https://argon-alcohol-pichu.kirinnee.workers.dev/images/email' ;;
pikachu) asset_base='https://argon-alcohol-pikachu.kirinnee.workers.dev/images/email' ;;
raichu) asset_base='https://lazytax.club/images/email' ;;
*)
  echo "Unknown landscape: $landscape (pichu, pikachu or raichu)" >&2
  exit 1
  ;;
esac

templates='[]'
while IFS=$'\t' read -r usage subject; do
  content="$(<"$dir/$usage.html")"
  content="${content//\{\{assetBase\}\}/$asset_base}"
  left="$(grep -o '{{[^}]*}}' <<<"$content" | grep -v '^{{code}}$' || true)"
  if [ -n "$left" ]; then
    echo "$usage.html has unfilled placeholders: $left" >&2
    exit 1
  fi
  templates="$(jq --arg u "$usage" --arg s "$subject" --arg c "$content" \
    '. + [{usageType: $u, subject: $s, content: $c}]' <<<"$templates")"
done < <(jq -r '.[] | [.usageType, .subject] | @tsv' "$dir/subjects.json")

jq --argjson t "$templates" '{config: (.config | .templates = $t)}' "$connector"
