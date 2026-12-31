#!/usr/bin/env bash
# prepare.sh vstest|mtp <sdk version> [suffix] : materialises an isolated fixture workspace and prints its path.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
platform=$1 sdk=$2
ws="$here/.work/$platform-$sdk${3:+-$3}"
rm -rf "$ws" && mkdir -p "$ws"
cp -r "$here/fixtures/$platform/." "$ws/"
mkdir -p "$ws/common" && cp "$here/fixtures/common/Fixture.cs" "$ws/common/"
cp "$here/fixtures/common/"Directory.*.targets "$ws/"
major="${sdk%%.*}"
runner=""; [[ $platform == mtp ]] && runner=', "test": { "runner": "Microsoft.Testing.Platform" }'
echo "{ \"sdk\": { \"version\": \"$sdk\", \"rollForward\": \"disable\" }$runner }" > "$ws/global.json"
cat > "$ws/Directory.Build.props" <<X
<Project>
  <Import Project="\$(MSBuildThisFileDirectory)notaro-spike.props" Condition="Exists('\$(MSBuildThisFileDirectory)notaro-spike.props')" />
  <PropertyGroup>
    <FixtureTfm>net10.0</FixtureTfm>
    <FixtureTfms>net$((major - 1)).0;net$major.0</FixtureTfms>
    <ImplicitUsings>disable</ImplicitUsings>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
X
cat > "$ws/Directory.Solution.props" <<X
<Project>
  <Import Project="\$(MSBuildThisFileDirectory)notaro-spike.props" Condition="Exists('\$(MSBuildThisFileDirectory)notaro-spike.props')" />
</Project>
X
cat > "$ws/nuget.config" <<X
<configuration><packageSources><clear />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  <add key="spike" value="$here/.work/feed" />
</packageSources></configuration>
X
echo "$ws"
