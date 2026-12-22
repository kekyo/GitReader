#!/bin/bash
# test-performance.sh [REPOSITORY [MODE [SAMPLES [WARMUPS [CONCURRENCY [TAG]]]]]]
# test-performance.sh REPOSITORY profile SAMPLES WARMUPS CONCURRENCY TAG COMMITS FILE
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
    if [[ $1 == profile ]]; then
        shift
        dotnet "$here/Benchmark/bin/Release/net10.0/Benchmark.dll" --profile "$path" "$@"
    else
        dotnet "$here/Benchmark/bin/Release/net10.0/Benchmark.dll" --tags "$path" "$@"
    fi
fi
