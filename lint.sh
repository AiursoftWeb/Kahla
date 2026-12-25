#!/bin/bash

# Security baseline checks.
security_failed=0

check_security_baseline() {
    local description="$1"
    local pattern="$2"
    local include="${3:-*.cs}"
    shift 2
    if [ "$#" -gt 0 ]; then shift; fi
    local targets=("$@")
    if [ "${#targets[@]}" -eq 0 ]; then
        targets=(src)
    fi
    local existing_targets=()
    for target in "${targets[@]}"; do
        if [ -e "$target" ]; then
            existing_targets+=("$target")
        fi
    done
    if [ "${#existing_targets[@]}" -eq 0 ]; then
        return 0
    fi
    local matches
    matches=$(grep -RInE --include="$include" "$pattern" "${existing_targets[@]}" || true)
    if [ -n "$matches" ]; then
        echo "$description"
        echo "$matches"
        security_failed=1
    fi
}

check_security_baseline "Unbounded request size is forbidden." 'DisableRequestSizeLimit'
check_security_baseline "Unbounded multipart bodies are forbidden." 'MultipartBodyLengthLimit[[:space:]]*=[[:space:]]*long\.MaxValue'
check_security_baseline "Generic file responses must not hard-code inline delivery." 'Content-Disposition.*inline'
check_security_baseline "Generic WebFile must remain attachment-only." 'bool[[:space:]]+inline'
check_security_baseline "Physical path boundaries must not use string prefix checks." 'physicalPath\.StartsWith\(root'
check_security_baseline "OIDC subjects must not bind through preferred_username." 'FindByNameAsync\(username\)'
check_security_baseline "OIDC SaveTokens must remain disabled to prevent oversized external cookies." 'SaveTokens[[:space:]]*=[[:space:]]*true'
check_security_baseline "SQLite Cache=Shared is forbidden in source code." '[Cc]ache[[:space:]]*=[[:space:]]*[Ss]hared' '*.cs' src
check_security_baseline "SQLite Cache=Shared is forbidden in configuration." '[Cc]ache[[:space:]]*=[[:space:]]*[Ss]hared' '*.json' src
check_security_baseline "Moq is forbidden in project dependencies." '<PackageReference[^>]*Include="Moq"' '*.csproj' src tests

if [ "$security_failed" -ne 0 ]; then
    exit 1
fi
# End security baseline checks.

# Configuration matches .gitlab-ci.yml
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export PATH=$PATH:$HOME/.dotnet/tools

RED='\033[0;31m'
GREEN='\033[0;32m'
NC='\033[0m' # No Color

# Cleanup only if not in CI (GitLab CI sets the CI variable)
if [ -z "$CI" ]; then
    trap 'rm -f analyze_output.xml' EXIT
fi

echo "Checking for JetBrains ReSharper Global Tools..."
command -v jb || { echo "Required tool 'jb' is missing." >&2; exit 1; }

echo "Restoring dependencies..."
dotnet restore --no-cache --configfile nuget.config || \
(echo "Restore failed. Retrying in 10 seconds..." && sleep 10 && dotnet restore --no-cache --configfile nuget.config) || \
{ echo -e "${RED}Linting FAILED! dotnet restore failed.${NC}" >&2; exit 1; }

echo "Running ReSharper Code Inspection..."
# 3 times retry because sometimes the first time will fail (copied from CI)
inspect_succeeded=0
for attempt in 1 2 3; do
    rm -f analyze_output.xml
    if jb inspectcode ./*.sln --output=analyze_output.xml --build -f=xml &> /dev/null && [ -s analyze_output.xml ]; then
        inspect_succeeded=1
        break
    fi
    if [ "$attempt" -lt 3 ]; then
        echo "Attempt $attempt failed, retrying..."
    fi
done

if [ "$inspect_succeeded" -ne 1 ]; then
    echo -e "${RED}Linting FAILED! ReSharper Code Inspection failed to generate analyze_output.xml after 3 attempts.${NC}" >&2
    exit 1
fi

if ! grep -q '<Report' analyze_output.xml || ! grep -q '</Report>' analyze_output.xml; then
    echo -e "${RED}Linting FAILED! ReSharper report analyze_output.xml is invalid or incomplete.${NC}" >&2
    exit 1
fi

echo "Filtering known false positives..."
# Current filters from .gitlab-ci.yml
sed -i '/InconsistentNaming/d' analyze_output.xml || exit 1
sed -i '/AssignNullToNotNullAttribute/d' analyze_output.xml || exit 1
sed -i '/UnusedAutoPropertyAccessor/d' analyze_output.xml || exit 1
sed -i '/DuplicateResource/d' analyze_output.xml || exit 1
sed -i '/NotOverriddenInSpecificCulture/d' analyze_output.xml || exit 1

# Check for warnings
# Mimic .gitlab-ci.yml logic: Fail if 'WARNING' string is found.
grep -q 'WARNING' analyze_output.xml
grep_status=$?
if [ "$grep_status" -eq 0 ]; then
    echo -e "${RED}Linting FAILED!${NC}"
    echo "Issues found:"

    # Filter issues to only show those with Severity="WARNING" or "ERROR"
    # Identify IssueTypes that are Warnings or Errors
    # We use grep and cut to extract the IDs purely from lines with Severity="WARNING" or "ERROR"
    WARNING_IDS=$(grep -E 'Severity="(WARNING|ERROR)"' analyze_output.xml | grep -o 'Id="[^"]*"' | cut -d'"' -f2)

    # Check if we found any IDs (to avoid syntax errors in loop if empty, though unlikely if grep passed)
    if [ ! -z "$WARNING_IDS" ]; then
        for ID in $WARNING_IDS; do
            # Find issues matching this TypeId
            # We assume one issue per line
            grep "TypeId=\"$ID\"" analyze_output.xml | while read -r line; do
                # Extract attributes using grep -o (lazy parsing)
                FILE=$(echo "$line" | grep -o 'File="[^"]*"' | cut -d'"' -f2 | sed 's/\\/\//g')
                LINE=$(echo "$line" | grep -o 'Line="[^"]*"' | cut -d'"' -f2)
                if [ -z "$LINE" ]; then
                     OFFSET=$(echo "$line" | grep -o 'Offset="[^"]*"' | cut -d'"' -f2)
                     if [ ! -z "$OFFSET" ]; then
                          LINE="Offset $OFFSET"
                     else
                          LINE="Unknown"
                     fi
                fi
                MSG=$(echo "$line" | grep -o 'Message="[^"]*"' | cut -d'"' -f2)

                echo "File: $FILE | Line: $LINE | Reason: $MSG"
            done
        done
    else
        echo "Warning severity found in header, but no specific IssueType IDs extracted. Check XML format."
    fi

    exit 1
elif [ "$grep_status" -eq 1 ]; then
    echo -e "${GREEN}Linting PASSED! No warnings found.${NC}"
else
    echo -e "${RED}Linting FAILED! Unable to inspect analyze_output.xml.${NC}" >&2
    exit 1
fi
