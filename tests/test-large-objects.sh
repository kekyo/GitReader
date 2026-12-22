#!/bin/bash
# Recheck tags and two complete trees in an existing test-large-repo.sh report.
set -euo pipefail
export LC_ALL=C GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
here=$(cd "$(dirname "$0")" && pwd)
out=$(cd "${1:?Missing report}" && pwd)
cd "$out/files"
test -f "$out/ready"
git for-each-ref --format='%(refname) %(objectname)' refs/tags > "$out/tag.names"
awk '{print $2 "^{}"}' "$out/tag.names" | git cat-file --batch-check='%(objecttype) %(objectname)' > "$out/tag.targets"
paste -d' ' "$out/tag.names" "$out/tag.targets" > "$out/tag.list"
{
    cat "$out/tag.list"
    git for-each-ref --format='%(if:equals=tag)%(objecttype)%(then)%(tagger)%00%(contents)%(else)%00%(end)%00' refs/tags
    awk '$3=="commit" {print $4, $1}' "$out/tag.list" | sort
} > "$out/tags.expected"
{ git rev-parse HEAD; tail -1 "$out/git.order"; } | awk '!seen[$0]++' > "$out/trees"
while read -r id; do
    git ls-tree -rtz "$id" > "$out/$id.tree"
done < "$out/trees"
for storage in files reftable; do
    cd "$out/$storage"
    base="$out/$storage"
    dotnet "$here/gitrefstest/bin/Release/net10.0/gitrefstest.dll" "$PWD" --annotations > "$base.tags"
    cmp "$out/tags.expected" "$base.tags"
    echo "$storage tags=$(wc -l < "$out/tag.list")"
    while read -r id; do
        blobs="$base.$id.blobs"
        dotnet "$here/gitexporttest/bin/Release/net10.0/gitexporttest.dll" --manifest "$PWD" "$id" "$blobs" > "$base.$id.tree"
        printf '%s %s' "$(git rev-parse "$id^{tree}")" "$id" | cmp - "$blobs.root"
        cmp "$out/$id.tree" "$base.$id.tree"
        while IFS= read -r -d '' pair; do
            hash=${pair%%$'\t'*}
            git cat-file blob "$hash" | cmp - "$blobs/$hash"
        done < "$blobs.paths"
        echo "$storage $id entries=$(tr -cd '\0' < "$base.$id.tree" | wc -c) blobs=$(tr -cd '\0' < "$blobs.paths" | wc -c)"
    done < "$out/trees"
done
