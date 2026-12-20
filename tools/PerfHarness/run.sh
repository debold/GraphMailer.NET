#!/usr/bin/env bash
# Usage: run.sh <name> "<serve options>" "<load options>" [settle seconds]
# Starts the service under test, runs one load, lets the queue settle, stops, keeps all output.
set -u
H="$(dirname "$0")/bin/Release/net10.0/GraphMailer.PerfHarness"
OUT="${PERF_OUT:-/tmp/perf}/$1"; rm -rf "$OUT"; mkdir -p "$OUT"
PORT=$((20000 + RANDOM % 20000))
$H serve --dir "$OUT/svc" --port $PORT $2 > "$OUT/serve.log" 2>&1 &
SPID=$!
for i in $(seq 1 100); do grep -q READY "$OUT/serve.log" && break; sleep 0.2; done
if [ -n "$3" ]; then $H load --port $PORT $3 > "$OUT/load.log" 2>&1; fi
sleep "${4:-0}"
kill -TERM $SPID; wait $SPID
echo "== $1"; grep -h "READY\|PREFILL\|DRAINED\|SUMMARY" "$OUT/serve.log"; cat "$OUT/load.log" 2>/dev/null
