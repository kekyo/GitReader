#!/bin/bash
# Run with a new output directory. Zero seconds runs each concurrency once.
set -euo pipefail
export LC_ALL=C GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
here=$(cd "$(dirname "$0")" && pwd)
mkdir "${1:?Usage: test-concurrent.sh REPORT [SECONDS]}"
out=$(cd "$1" && pwd)
duration=${2:-1800}
format=ref-format
usage=$(git init -h 2>&1 || true)
if [[ "$usage" == *--ref-storage-format* ]]; then format=ref-storage-format; fi
repositories=(sha1-files sha1-reftable sha256-files sha256-reftable)
for storage in "${repositories[@]}"; do
    git init -q --template= --object-format="${storage%-*}" "--$format=${storage#*-}" -b main "$out/$storage"
    cd "$out/$storage"
    git config user.name Test
    git config user.email reader@example.org
    git config gc.auto 0
    git config gc.autoDetach false
    for ((i=0; i<2048; i++)); do printf '%s-%05d-ABCDEFGHIJKLMNOPQRSTUVWXYZ\n' "$storage" "$i"; done > data
    git add data
    for ((i=0; i<32; i++)); do git commit --allow-empty -qm "$storage-$i"; done
    git rev-list --reverse HEAD > ids
    git rev-parse HEAD:data > blob
    git repack -adq
done
cd "$out"
git --version > environment
dotnet --info >> environment
date -u >> environment
dotnet "$here/Benchmark/bin/Release/net10.0/Benchmark.dll" --stress "$out" "$duration" > readings.csv 2> events &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
progress=-1
last=$SECONDS
step=0
while kill -0 "$pid" 2>/dev/null; do
    for storage in "${repositories[@]}"; do
        if [[ -f "$storage/maintenance" ]]; then
            git -C "$storage" commit --allow-empty -qm "maintenance-$step"
            if (( (step / 2 + step % 2) % 2 == 0 )); then
                command=(repack -adq)
            else
                command=(gc --quiet)
            fi
            echo "$step $storage git ${command[*]}" >> operations
            git -C "$storage" "${command[@]}"
            rm "$storage/maintenance"
            ((++step))
        fi
    done
    size=$(stat -c %s readings.csv 2>/dev/null || echo 0)
    if (( size != progress )); then
        last=$SECONDS
        progress=$size
    elif (( SECONDS - last > 45 )); then
        tail -n2 readings.csv >&2
        tail -n8 events >&2
        timeout 20 dotnet-stack report -p "$pid" > stacks 2>&1 || true
        timeout 60 dotnet-dump collect -p "$pid" -o "$out/stalled.dmp" || true
        exit 124
    fi
    sleep 0.25
done
trap - EXIT
wait "$pid"
date -u >> environment
tail -1 readings.csv
