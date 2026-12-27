#!/bin/bash
# Prints the time and collection pauses of each benchmark. Build Ava.sln with -c Release first.
# Leaves the compiled benchmarks in benchmarks/bin.
set -e
cd "$(dirname "$0")"
mkdir -p bin
TIMEFORMAT='time: %R s elapsed, %U s user'
for source in *.ava; do
    name=${source%.ava}
    dotnet ../src/Compiler.Cli/bin/Release/net10.0/ava.dll build "$source" -o "bin/$name" > /dev/null
    echo "== $name"
    export AVA_GC_STATS=1
    time "bin/$name"
done
