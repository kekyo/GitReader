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
# checkout-index honors .gitattributes (including eol=crlf and smudge filters).
# Override them in a private Git directory to compare the original blob bytes.
git init -q --template= --object-format="$(git -C "$path" rev-parse --show-object-format)" -b main "$out"
mkdir -p "$out/.git/info"
git -C "$path" rev-parse --path-format=absolute --git-path objects > "$out/.git/objects/info/alternates"
echo '* -text !eol -filter -ident -working-tree-encoding' > "$out/.git/info/attributes"
git -C "$out" read-tree "$oid"
git -C "$out" -c core.symlinks=false checkout-index -a --prefix="$out/expected/"
dotnet "$here/gitexporttest/bin/Release/net10.0/gitexporttest.dll" --no-recurse-submodules "$path" "$oid" "$out/actual"
diff -ru --no-dereference "$out/expected" "$out/actual"
