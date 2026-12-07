#!/bin/bash
# Experiment: can the Ally wake itself from hibernate on a timer? Copies hibernate-wake-test.ps1 to the Ally and
# runs it there over SSH (see that file for what each action does).
# Usage: scripts/experiments/hibernate-wake-test.sh [status | arm [minutes] | result | cleanup | disable]
set -euo pipefail
HOST=${ALLY_HOST:-ally}
ACTION=${1:-status}
MINUTES=${2:-10}
case "$ACTION" in
  status|arm|result|cleanup|disable) ;;
  *) echo "usage: $0 [status | arm [minutes] | result | cleanup | disable]"; exit 1 ;;
esac
[[ "$MINUTES" =~ ^[0-9]+$ ]] || { echo "minutes must be a number"; exit 1; }
cd "$(dirname "$0")"
scp -q hibernate-wake-test.ps1 "$HOST:hibernate-wake-test.ps1"
ssh "$HOST" "powershell -NoProfile -ExecutionPolicy Bypass -File \"\$env:USERPROFILE\\hibernate-wake-test.ps1\" $ACTION $MINUTES"
