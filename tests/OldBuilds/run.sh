#!/usr/bin/env bash
# Runs the real code of older builds on throwaway data folders and checks that none of them changes a contacts file of
# format 3 (docs/identity.md, "Older builds"). Not part of CI: it builds two old commits. Exits non-zero when an old
# build changes such a file, when the control run changes nothing, or when a commit is missing from this clone.
set -euo pipefail

app=v0.2.0
service=f18fd4c
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)

for commit in "$app" "$service"; do
  if ! git -C "$repo" cat-file -e "$commit^{commit}" 2> /dev/null; then
    echo "The commit $commit is missing from this clone; fetch it (with tags) first." >&2
    exit 2
  fi
done

work=$(mktemp -d "${TMPDIR:-/tmp}/verdict-old-builds.XXXXXX")
trap 'rm -rf "$work"' EXIT
# The real path: on macOS the temp folder is reached through a link, which the build does not follow.
work=$(cd "$work" && pwd -P)

# project <tree> <symbol> <source project>: the small program inside a tree. Its name is the one the app opens its
# internal types to; the key comes from the tree's Directory.Build.props.
project() {
  mkdir "$work/$1/tests/OldBuilds"
  cp "$here"/*.cs "$work/$1/tests/OldBuilds/"
  cat > "$work/$1/tests/OldBuilds/OldBuilds.csproj" << PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>Verdict.Desktop.Tests</AssemblyName>
    <RootNamespace>OldBuilds</RootNamespace>
    <DefineConstants>\$(DefineConstants);$2</DefineConstants>
    <NoWarn>\$(NoWarn);CS8002</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../src/$3/$3.csproj" />
  </ItemGroup>
</Project>
PROJECT
  echo "Building $1"
  if ! dotnet build "$work/$1/tests/OldBuilds" -o "$work/bin/$1" -m:1 -v q --nologo > "$work/$1.log" 2>&1; then
    tail -n 30 "$work/$1.log" >&2
    exit 3
  fi
}

for commit in "$app" "$service"; do
  mkdir -p "$work/$commit/tests"
  git -C "$repo" archive --format=tar "$commit" -- \
    src Directory.Build.props Verdict.snk nuget.config .editorconfig LICENSE.md docs | tar -xf - -C "$work/$commit"
done

# The current code as it is in the working tree, committed or not.
mkdir -p "$work/current/tests"
(cd "$repo" && git ls-files -z --cached --others --exclude-standard -- \
  src Directory.Build.props Verdict.snk nuget.config .editorconfig LICENSE.md docs \
  | while IFS= read -r -d '' file; do if [ -f "$file" ]; then printf '%s\0' "$file"; fi; done \
  | tar --null -T - -cf -) | tar -xf - -C "$work/current"

project "$app" OLD_APP Verdict.Desktop
project "$service" OLD_SERVICE Verdict.Requests
project current CURRENT Verdict.Desktop

mkdir "$work/data"
dotnet "$work/bin/current/Verdict.Desktop.Tests.dll" "$work/data" \
  "$app" "$work/bin/$app/Verdict.Desktop.Tests.dll" \
  "$service" "$work/bin/$service/Verdict.Desktop.Tests.dll"
