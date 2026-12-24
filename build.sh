#!/bin/sh
# Compiles everything on a Mac or Linux machine; running the app takes Windows.
cd "$(dirname "$0")" && "${DOTNET_ROOT:+$DOTNET_ROOT/}dotnet" build "$@" 2>&1 | grep -E "error|warn|Elapsed" | sed 's/ \[.*//' | sort -u
