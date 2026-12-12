#!/bin/sh
set -eu

cd "$(dirname "$0")"
project=Borderland.Dreams.Web/Borderland.Dreams.Web.csproj

dotnet build "$project"

exec dotnet run --project "$project" --no-build --launch-profile https
