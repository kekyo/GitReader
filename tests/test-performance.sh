#!/bin/bash
# test-performance.sh [REPOSITORY [MODE [SAMPLES [WARMUPS [CONCURRENCY [TAG]]]]]]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
path=${1:-"$here/git"}
if (( $# == 0 )) && [[ ! -d "$path/.git" ]]; then
    git clone --no-checkout https://github.com/git/git.git "$path"
fi
if (( $# < 2 )); then
    time dotnet "$here/gitlogtest/bin/Release/net10.0/gitlogtest.dll" "$path" > /dev/null
else
    shift
    echo "$(git --version) SDK=$(dotnet --version) HEAD=$(git -C "$path" rev-parse HEAD) args=$*" >&2
    dotnet "$here/Benchmark/bin/Release/net10.0/Benchmark.dll" --tags "$path" "$@"
fi
