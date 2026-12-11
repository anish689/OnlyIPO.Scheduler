#!/usr/bin/env bash
set -euo pipefail

test "$#" -eq 0
test "${GITHUB_EVENT_NAME:-}" = workflow_dispatch
test "${GITHUB_REF:-}" = refs/heads/main
echo 'Bounded financial acceptance: four audited issuers; not scheduled full recovery.'

first=true
for slug in atomberg-technologies-limited-ipo social-worth-technologies-limited-ipo oyo-ipo govindah-nutrition-limited-ipo; do
  if [ "$first" = false ]; then sleep 1; fi
  first=false
  Financials__Slug="$slug" Financials__RequireReviewedCoverage=true dotnet IPOOnly.Scheduler.dll --financials-once
done
