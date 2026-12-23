#!/bin/bash
set -eu
if compgen -G "$1/FSharp.*.nupkg" || grep -F 'FSharp.GitReader' GitReader.sln GitReader.Core/Properties/AssemblyInfo.cs; then
    echo "The F# facade is still present." >&2
    exit 1
fi
test "$(find "$1" -name '*.nupkg' | wc -l)" = 2
