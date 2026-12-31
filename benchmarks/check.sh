#!/bin/bash
# Fails if programs or the compiler need more time, memory, or space than they may. The limits are in
# compiler/Budgets.cs. Close other programs first, because they can make this fail.
set -e
cd "$(dirname "$0")/.."
dotnet build -c Release Ava.sln --verbosity quiet
dotnet benchmarks/compiler/bin/Release/net10.0/Compiler.Benchmarks.dll --check
