# Sourced by scale.sh. Keep the object population identical within each series.
count=10000
for unique in 10000 5000 1000 1; do
    targets light "$unique" 0
done
for kind in light mixed annotated; do
    targets "$kind" "$count" 64
done
count=100
for bytes in 64 8192 1048576; do
    targets annotated "$count" "$bytes"
done
count=1000
for split in 1 2 20 200; do
    targets light "$count" 0 "$split"
done

# With a geometric factor of one, equally sized transactions stay separated.
# Alternate two targets without recording reflogs. Every stack ends on HEAD.
for n in 1 10 100 1000; do
    name=stack-$n
    count=1
    if [[ ! -f "$out/$name/ready" ]]; then
        init "$name"
        git config reftable.geometricFactor 1
        git commit --allow-empty -qm zero
        git commit --allow-empty -qm one
        git repack -adq
        a=$(git rev-parse HEAD)
        b=$(git rev-parse HEAD~)
        if (( n == 1 )); then git tag sample "$a"; else git tag sample "$b"; fi
        git pack-refs --all
        for ((i=1;i<n;++i)); do
            if ((i%2)); then value=$a; else value=$b; fi
            printf 'start\nupdate refs/tags/sample %s\ncommit\n' "$value"
        done | git update-ref --stdin >/dev/null
        touch ready
    fi
    check tags
    test "$tables" -eq "$n"
    test "$(git rev-parse HEAD)" = "$(git rev-parse sample)"
done

# The small regression fixture contains both OFS_DELTA and REF_DELTA chains.
if [[ ! -f "$out/depth/ready" ]]; then
    mkdir "$out/depth"
    cd "$out/depth"
    if [[ $hash == sha256 ]]; then
        unzip -q "$here/../../GitReader.Tests/artifacts/delta-formats.zip" 'sha256-reftable/*'
        mv sha256-reftable/.git .
        rmdir sha256-reftable
    else
        unzip -q "$here/../../GitReader.Tests/artifacts/delta-depth.zip"
        git refs migrate --ref-format=reftable --reflog
    fi
    git pack-refs --all
    touch ready
fi
name=depth
count=8
check tags
git verify-pack -v .git/objects/pack/*.idx > "$out/depth.objects"
for target in ofs00 ofs01 ofs10 ofs50 ref00 ref01 ref10 ref50; do
    name=depth-$target
    oid=$(git rev-parse "$target")
    test "$(git cat-file blob "$oid")" = "${target:0:3}:${target:3}"
    test "$(awk -v id="$oid" '$1==id {print $6+0}' "$out/depth.objects")" -eq "$((10#${target:3}))"
    measure blob "$target"
done
