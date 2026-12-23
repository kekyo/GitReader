# Sourced in a subshell by verify.sh for each object and reference format.
# Force an isolated pack for each case. Git chooses which blob is the delta.
base="$scratch/objects-$hash-$storage"
git init -q --template= --object-format="$hash" "--$format=$storage" -b main "$base"
cd "$base"
git config gc.auto 0
awk 'BEGIN { for (i=0; i<450; i++) print "Line " i " refers to line " i+30 }' > file
for i in 0 1; do
    if (( i )); then echo modified >> file; fi
    git add file
    git commit -qm "version $i"
    git tag -a "release-$i" -m "release $i"
    git tag "blob-$i" HEAD:file
done
git pack-refs --all
for kind in loose full OFS_DELTA REF_DELTA; do
    repo="$base-$kind"
    cp -R "$base" "$repo"
    cd "$repo"
    test "$(git rev-parse --show-object-format)" = "$hash"
    test "$(git rev-parse "--show-$format")" = "$storage"
    echo "$hash $storage $kind"
    if [[ $kind == loose ]]; then
        tag=release-1
        id=$(git rev-parse "$tag:file")
        test -f ".git/objects/${id:0:2}/${id:2}"
    else
        case $kind in
            full) options=(--window=0); type=3 ;;
            OFS_DELTA) options=(--delta-base-offset); type=6 ;;
            REF_DELTA) options=(--no-delta-base-offset); type=7 ;;
        esac
        pack=.git/objects/pack/pack-$(git pack-objects -q --all --threads=1 --index-version=2 "${options[@]}" .git/objects/pack/pack)
        git prune-packed
        test "$(git count-objects -v | awk '$1=="count:" {print $2}')" = 0
        # verify-pack reports the depth and offset. Read the actual type from
        # the entry header because both kinds of deltas are listed as blobs.
        git verify-pack -v "$pack.idx" > "$scratch/pack"
        read -r id offset depth < <(awk -v t="$type" '$2=="blob" && ((t==3 && NF==5) || (t!=3 && $6==1)) {print $1,$5,$6+0; exit}' "$scratch/pack")
        byte=$(od -An -tu1 -j "$offset" -N1 "$pack.pack")
        (( ((byte >> 4) & 7) == type ))
        if [[ $(git rev-parse release-1:file) == "$id" ]]; then tag=release-1; else tag=release-0; fi
        test "$(git rev-parse "$tag:file")" = "$id"
        echo "$id depth=$depth"
    fi
    check_details "$repo"
    commit=$(git rev-parse "$tag^{commit}")
    samples="$repo.samples"
    git ls-tree -rtz "$commit" > "$scratch/expected"
    dotnet "$scripts/gitexporttest/bin/Release/net10.0/gitexporttest.dll" \
        --manifest "$repo" "$commit" "$samples" > "$scratch/actual"
    cmp "$scratch/expected" "$scratch/actual"
    printf '%s %s' "$(git rev-parse "$tag^{tree}")" "$commit" | cmp - "$samples.root"
    git cat-file blob "$id" | cmp - "$samples/$id"
    check_status
    echo staged > added
    git add added
    echo changed >> file
    echo untracked > other
    check_status
done
