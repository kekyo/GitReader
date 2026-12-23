#!/bin/bash
set -euo pipefail

# GitReader
# Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
#
# Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

here=$(cd "$(dirname "$0")" && pwd)
driver=${1:-"$here/bin/Release/net11.0/gitfetchtest.dll"}
scratch=$(mktemp -d)
trap 'if [[ -n ${server:-} ]]; then kill "$server" 2>/dev/null || true; wait "$server" || true; fi; rm -rf "$scratch"' EXIT
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME=Reader GIT_COMMITTER_NAME=Reader
export GIT_AUTHOR_EMAIL=reader@example.org GIT_COMMITTER_EMAIL=reader@example.org
cd "$scratch"
mkdir repos empty
cp "$here/HttpBackend.cs" .
cat > Server.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
</Project>
EOF
dotnet build -v:q
openssl req -x509 -newkey rsa:2048 -nodes -keyout key.pem -out cert.pem -days 1 \
    -subj "/CN=127.0.0.1" -addext 'subjectAltName=IP:127.0.0.1' 2>/dev/null
dotnet bin/Debug/net11.0/Server.dll >server.log 2>&1 &
server=$!
while [[ ! -s addresses ]]; do kill -0 "$server" || { cat server.log; exit 1; }; sleep 0.1; done
runtime=$(command -v dotnet)
client() {
    PATH="$scratch/empty" SSL_CERT_FILE="$scratch/cert.pem" "$runtime" "$driver" "$@"
}

formats=(files)
if [[ $(git init -h 2>&1 || true) == *--ref-format* ]]; then formats+=(reftable); fi
for hash in sha1 sha256; do
    for format in "${formats[@]}"; do
        repo="repos/$hash-$format"
        storage=()
        if [[ $format == reftable ]]; then storage+=(--ref-format=reftable); fi
        git init --template= -q -b trunk --object-format="$hash" "${storage[@]}" "$repo"
        echo Hello > "$repo/hello"
        git -C "$repo" add hello
        git -C "$repo" commit -qm Initial
        git -C "$repo" branch team/topic
        previous=$(git -C "$repo" rev-parse HEAD)
        mkdir "$repo/bin"
        echo run > "$repo/bin/実行"
        chmod +x "$repo/bin/実行"
        echo sibling > "$repo/bin.txt"
        for i in 1 2 3 4; do
            seq 1 5000 > "$repo/f$i"
            echo "$i" >> "$repo/f$i"
        done
        git -C "$repo" add .
        git -C "$repo" commit -qm Second
        git -C "$repo" tag -am Version v1
        head=$(git -C "$repo" rev-parse HEAD)
        tag=$(git -C "$repo" rev-parse v1)
        while read -r address; do
            url="$address/$hash-$format"
            echo "Checking $url"
            client "$url" >refs
            grep -Fxi "HEAD trunk $hash" refs
            grep -Fx "branch team/topic $previous" refs
            grep -Fx "tag v1 $tag $head" refs
            dest="$hash-$format-${url%%:*}"
            client clone "$url" "$dest"
            test ! -e "$dest/.git/index" && test ! -e "$dest/hello" || exit 1
            test "$(git -C "$dest" rev-parse --show-object-format)" = "$hash"
            test ! -e "$dest/.git/reftable"
            git -C "$dest" fsck --full --strict
            git -C "$dest" verify-pack -v "$scratch/$dest"/.git/objects/pack/*.idx >verify
            grep 'chain length' verify
            client read "$dest" >local
            grep -Fx "branch trunk $head" local
            grep -Fx "branch origin/team/topic $previous" local
            grep -Fx "tag v1" local
            grep -Fx "commit $previous" local
            client blob "$dest" "$(git -C "$repo" rev-parse HEAD:f1)" >blob
            cmp blob "$repo/f1"
            client export "$dest" "$head" "$dest-files"
            client export "$dest" "$previous" "$dest-old"
            cmp "$dest-files/f1" "$repo/f1"
            cmp "$dest-old/hello" "$repo/hello"
            test ! -e "$dest-files/.git"
            test ! -e "$dest-old/f1"
            client clone "$url" "$dest-single" --primitive --single --branch=team/topic
            test "$(git -C "$dest-single" rev-parse HEAD)" = "$previous"
            test "$(git -C "$dest-single" for-each-ref --format='%(refname)' refs/remotes)" = refs/remotes/origin/team/topic
            test -z "$(git -C "$dest-single" tag)"
            git -C "$dest-single" fsck --full --strict
            client clone "$url" "$dest-work" --checkout
            test -s "$dest-work/.git/index"
            test -x "$dest-work/bin/実行"
            cmp "$dest-work/f1" "$repo/f1"
            git -C "$dest-work" fsck --full --strict
            test -z "$(git -C "$dest-work" status --porcelain)"
            test "$(git -C "$dest-work" write-tree)" = "$(git -C "$repo" rev-parse 'HEAD^{tree}')"
            client clone "$url" "$dest-shallow" --depth=1 --single --checkout
            git -C "$dest-shallow" fsck --full --strict
            test "$(cat "$dest-shallow/.git/shallow")" = "$head"
            test "$(git -C "$dest-shallow" rev-list --count HEAD)" = 1
            client read "$dest-shallow" >local
            test "$(grep -c '^commit ' local)" = 1
            cmp "$dest-shallow/f1" "$repo/f1"
        done <addresses

        echo Updated >> "$repo/hello"
        git -C "$repo" commit -qam Third
        next=$(git -C "$repo" rev-parse HEAD)
        git -C "$repo" branch new/topic
        while read -r address; do
            dest="$hash-$format-${address%%:*}"
            echo Local > "$dest/hello"
            sha256sum "$dest"/.git/objects/pack/* "$dest"/.git/{HEAD,refs/heads/trunk} "$dest/hello" >before
            client fetch "$dest"
            sha256sum -c --quiet before
            git -C "$dest" fsck --full --strict
            client read "$dest" >local
            grep -Fx "branch trunk $head" local
            grep -Fx "branch origin/trunk $next" local
            grep -Fx "branch origin/new/topic $next" local
            test ! -e "$dest/.git/FETCH_HEAD"
            test -z "$(find "$dest/.git" -name '*.lock' -o -name '*.keep')"
            test "$(find "$dest/.git" -name '*.pack' | wc -l)" = 2
            find "$dest" -type f -printf '%p %T@\n' | sort >before
            client fetch "$dest"
            find "$dest" -type f -printf '%p %T@\n' | sort >after
            diff -u before after
            client fetch "$dest-single"
            test "$(git -C "$dest-single" for-each-ref --format='%(refname)' refs/remotes)" = refs/remotes/origin/team/topic
            sha256sum "$dest-work/.git/index" "$dest-work/hello" >work
            client fetch "$dest-work"
            sha256sum -c --quiet work
            test -z "$(git -C "$dest-work" status --porcelain)"
            client fetch "$dest-shallow"
            git -C "$dest-shallow" fsck --full --strict
            test "$(git -C "$dest-shallow" rev-list --count origin/trunk)" = 2
            client clone "$address/$hash-$format" "$dest-two" --depth=2 --single --primitive
            git -C "$dest-two" fsck --full --strict
            test "$(git -C "$dest-two" rev-list --count HEAD)" = 2
            client read "$dest-two" >local
            test "$(grep -c '^commit ' local)" = 2
        done <addresses
    done
done
