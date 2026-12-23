#!/bin/bash
set -eu
if compgen -G "$1/GitReader.Core.*.nupkg" || grep -F 'GitReader.Core' GitReader.sln GitReader/GitReader.csproj; then
    echo "GitReader.Core is still a separate project or package." >&2
    exit 1
fi
test "$(find "$1" -name '*.nupkg' | wc -l)" = 1
