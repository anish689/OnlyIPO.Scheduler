#!/usr/bin/env bash
set -euo pipefail

test "$#" -eq 0
test "${GITHUB_EVENT_NAME:-}" = workflow_dispatch
test "${GITHUB_REF:-}" = refs/heads/main
echo 'Bounded financial acceptance: three fixed issuers; not scheduled full recovery.'

first=true
for slug in integris-medtech-limited-ipo tmc-transformers-india-limited-ipo travelstack-tech-limited-ipo; do
  if [ "$first" = false ]; then sleep 1; fi
  first=false
  Financials__Slug="$slug" Financials__RequireReviewedCoverage=true dotnet IPOOnly.Scheduler.dll --financials-once
done
