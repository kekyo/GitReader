#!/bin/bash
set -euo pipefail

# GitReader
# Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
#
# Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

feed=$(cd "${1:?Specify the package output directory}" && pwd)
cd "$(dirname "$0")/../.."
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
shopt -s nullglob
packages=("$feed"/*.nupkg)
if [[ ${#packages[@]} != 2 || ${packages[0]} != "$feed"/GitReader.[0-9]*.nupkg ]]; then
    echo "Expected GitReader and GitReader.Fetch in $feed, found: ${packages[*]}" >&2
    exit 1
fi
package=${packages[0]}
version=${package##*/GitReader.}
version=${version%.nupkg}

# Compare the actual package with the targets declared by the library.
targets=$(dotnet msbuild GitReader/GitReader.csproj -nologo -getProperty:TargetFrameworks)
IFS=';' read -ra frameworks <<< "$targets"
for framework in "${frameworks[@]}"; do
    echo "lib/$framework/GitReader.dll"
    echo "lib/$framework/GitReader.xml"
done | sort > "$scratch/expected"
unzip -Z1 "$package" | grep -E '\.dll$|^lib/.*\.xml$' | sort > "$scratch/actual"
diff -u "$scratch/expected" "$scratch/actual"
unzip -q "$package" 'GitReader.nuspec' 'lib/*' -d "$scratch"
for framework in "${frameworks[@]}"; do
    test -s "$scratch/lib/$framework/GitReader.xml"
    monop --refs -r:"$scratch/lib/$framework/GitReader.dll"
done > "$scratch/references"
if grep -iE 'GitReader\.(Core|Fetch)|FSharp\.(GitReader|Core)' "$scratch/GitReader.nuspec" "$scratch/references"; then
    echo "Unexpected package or assembly dependency." >&2
    exit 1
fi

fetch="$feed/GitReader.Fetch.$version.nupkg"
targets=$(dotnet msbuild GitReader.Fetch/GitReader.Fetch.csproj -nologo -getProperty:TargetFrameworks)
IFS=';' read -ra frameworks <<< "$targets"
for framework in "${frameworks[@]}"; do
    echo "lib/$framework/GitReader.Fetch.dll"
    echo "lib/$framework/GitReader.Fetch.xml"
done | sort > "$scratch/expected"
unzip -Z1 "$fetch" | grep -E '\.dll$|^lib/.*\.xml$' | sort > "$scratch/actual"
diff -u "$scratch/expected" "$scratch/actual"
unzip -p "$fetch" GitReader.Fetch.nuspec > "$scratch/Fetch.nuspec"
test "$(grep -Fc "dependency id=\"GitReader\" version=\"[$version]\"" "$scratch/Fetch.nuspec")" = "${#frameworks[@]}"
unzip -q "$fetch" 'lib/*' -d "$scratch"

# RelaxVersioner embeds CommitId as a UTF-8 assembly attribute. A new nuspec
# alone does not guarantee the incremental build regenerated every assembly.
revision=$(git rev-parse HEAD)
for file in "$scratch"/*.nuspec "$scratch"/lib/*/*.dll; do
    if ! LC_ALL=C grep -aFq "$revision" "$file"; then
        echo "Missing build revision $revision in $file" >&2
        exit 1
    fi
done

# Build outside the solution, with only the freshly packed NuGet feed.
export NUGET_PACKAGES="$scratch/packages"
for source in tests/package tests/gitrefstest samples/gitlog samples/gitexport tests/gitfetchtest; do
    name=${source##*/}
    project="$scratch/$name"
    mkdir "$project"
    cp "$source/Program.cs" "$project/"
    cat > "$project/$name.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$(ReaderPackage)" Version="[$(GitReaderVersion)]" />
  </ItemGroup>
</Project>
PROJECT
    dependency=GitReader
    if [[ $name == gitfetchtest ]]; then dependency=GitReader.Fetch; fi
    dotnet build "$project" -c Release -o "$project/out" --source "$feed" -p:GitReaderVersion="$version" -p:ReaderPackage="$dependency"
done
bash tests/gitfetchtest/verify.sh "$scratch/gitfetchtest/out/gitfetchtest.dll"

export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
for hash in sha1 sha256; do
    repo="$scratch/repo-$hash"
    git init -q --template= --object-format="$hash" -b main "$repo"
    echo "Package test" > "$repo/README"
    git -C "$repo" add README
    git -C "$repo" -c user.name=Reader -c user.email=test@example.org commit -qm "Initial commit"
    head=$(git -C "$repo" rev-parse HEAD)
    dotnet "$scratch/package/out/package.dll" "$repo" > "$scratch/id"
    diff -u <(echo "$head") "$scratch/id"
    dotnet "$scratch/gitrefstest/out/gitrefstest.dll" "$repo" > "$scratch/refs"
    grep -Fx "HEAD main $head" "$scratch/refs"
    dotnet "$scratch/gitlog/out/gitlog.dll" "$repo" > "$scratch/log"
    grep -Fx "commit $head (HEAD -> main)" "$scratch/log"
    dotnet "$scratch/gitexport/out/gitexport.dll" "$repo" "$head" "$scratch/export-$hash"
    cmp "$repo/README" "$scratch/export-$hash/README"
done
