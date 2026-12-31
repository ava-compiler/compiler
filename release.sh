#!/bin/bash
# Makes the package that people download, in the folder 'release', and tests what is in it.
# It publishes nothing. Close other programs first, because it also checks times.
set -e
cd "$(dirname "$0")"
root=$PWD
out=$root/release
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

echo "== Build"
dotnet build Ava.sln --verbosity quiet
dotnet publish src/Compiler.Cli -c Release -r linux-x64 -p:AvaRelease=true -o "$work/publish" --verbosity quiet
version=$("$work/publish/ava" version | cut -d ' ' -f 2)
name=ava-$version-linux-x64

# Parts of .NET are in the program, so its licenses must come along.
runtime=$(grep -o '/.*/microsoft.netcore.app.runtime.nativeaot.linux-x64/[0-9.]*' src/Compiler.Cli/obj/Release/net10.0/linux-x64/native/ava.ilc.rsp | head -n 1)
mkdir "$work/$name"
cp "$work/publish/ava" LICENSE CHANGELOG.md "$work/$name/"
mkdir "$work/$name/dotnet-licenses"
install -m 644 "$runtime/LICENSE.TXT" "$runtime/THIRD-PARTY-NOTICES.TXT" "$work/$name/dotnet-licenses/"
mkdir -p "$out"
rm -f "$out/$name.tar.gz" "$out/$name.tar.gz.sha256"
# Names of users and times of files on this computer do not belong in it.
tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@$(git log -1 --format=%ct)" -C "$work" -c "$name" | gzip -9n > "$out/$name.tar.gz"
(cd "$out" && sha256sum "$name.tar.gz" > "$name.tar.gz.sha256")

echo "== Try the package without .NET and with a new home folder"
mkdir "$work/user"
(cd "$out" && sha256sum --check --quiet "$name.tar.gz.sha256")
tar -xzf "$out/$name.tar.gz" -C "$work/user"
ava=$work/user/$name/ava
if strings -a "$ava" | grep -F -e "$root" -e "$HOME"; then
    echo "The program contains folders of this computer."
    exit 1
fi
(cd "$work/user" && env -i PATH=/usr/bin:/bin HOME="$work/user" sh -ec '"$1" new app && cd app && "$1" build && "$1" run && "$1" test && "$1" build --debug' sh "$ava")

echo "== All tests, with the package as the command 'ava'"
export AVA_COMMAND=$ava
parts=()
for part in 1 2 3; do
    dotnet tests/Compiler.Tests/bin/Debug/net10.0/Compiler.Tests.dll $part/3 > "$work/tests.$part" 2>&1 &
    parts+=($!)
done
failed=
for part in "${parts[@]}"; do
    wait "$part" || failed=yes
done
grep -h -A8 '^FAIL' "$work"/tests.? || true
tail -qn 1 "$work"/tests.?
[ -z "$failed" ]

echo "== Budgets"
benchmarks/check.sh
echo "Done: release/$name.tar.gz"
