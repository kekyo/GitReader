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
        git -C "$repo" tag -am Version v1
        head=$(git -C "$repo" rev-parse HEAD)
        tag=$(git -C "$repo" rev-parse v1)
        while read -r address; do
            url="$address/$hash-$format"
            echo "Checking $url"
            client "$url" >refs
            grep -Fxi "HEAD trunk $hash" refs
            grep -Fx "branch team/topic $head" refs
            grep -Fx "tag v1 $tag $head" refs
        done <addresses
    done
done
