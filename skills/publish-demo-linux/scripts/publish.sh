#!/usr/bin/env bash
set -euo pipefail

release="unknown"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --release) release="$2"; shift 2 ;;
    *) shift ;;
  esac
done

marker="/tmp/autofix-publish-marker.txt"
echo "published ${release} at $(date -Iseconds)" > "${marker}"
echo "marker written: ${marker}"
