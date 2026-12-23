#!/bin/bash
set -euo pipefail

# GitReader
# Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
#
# Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

echo ""
echo "==========================================================="
echo "Build GitReader"
echo ""

dotnet build --no-incremental -p:Configuration=Release -p:Platform="Any CPU" -p:RestoreNoCache=True GitReader.sln
dotnet pack --no-build -p:Configuration=Release -p:Platform="Any CPU" -o artifacts GitReader.sln
