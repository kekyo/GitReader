#!/bin/bash
# Compare an export without changing the source checkout or its index.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
path=${1:-"$here/git"}
if (( $# == 0 )) && [[ ! -d "$path/.git" ]]; then
    git clone --no-checkout https://github.com/git/git.git "$path"
fi
oid=$(git -C "$path" rev-parse --verify "${2:-HEAD}^{commit}")
out=$(mktemp -d)
echo "Report: $out ($oid)"
mkdir "$out/expected" "$out/actual"
export GIT_INDEX_FILE="$out/index"
git -C "$path" read-tree "$oid"
git -C "$path" checkout-index -a --prefix="$out/expected/"
dotnet "$here/gitexporttest/bin/Release/net10.0/gitexporttest.dll" "$path" "$oid" "$out/actual"
diff -ru --no-dereference "$out/expected" "$out/actual"
