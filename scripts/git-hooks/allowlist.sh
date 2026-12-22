# Public source and distribution files. Keep in sync with .gitignore.
root='\.gitignore|\.gitattributes|\.editorconfig|Picvium\.slnx|Directory\.(Build|Packages)\.props|global\.json|(README|CHANGELOG|License|THIRD_PARTY_NOTICES)\.md'
code='(src|tests|tools)/.+\.(cs|csproj|cpp|h|axaml|manifest|lang)|src/Picvium\.App/(fonts/[^/]+\.(otf|txt)|themes/(README\.txt|default/theme\.json))'
tests='tests/[^/]+/(xunit\.runner\.json|FixtureGenerator/[^/]+\.(py|ps1)|Fixtures/[^/]+\.[a-z0-9]+)'
build='scripts/[^/]+\.ps1|scripts/git-hooks/(allowlist\.sh|pre-commit|pre-push)|installer/inno/[^/]+\.iss|assets/icons/[^/]+\.svg'
logo='branding/exports/(platform/picvium\.ico|png/(dark/picvium-icon-(32|256)|light/picvium-icon-(128|512))\.png)'
wordmark='wordmark/exports/png/(dark/picvium-wordmark-320|light/picvium-wordmark-(320|480|960))\.png'
PICVIUM_ALLOW="^($root|$code|$tests|$build|design/($logo|$wordmark)|docs/.+|licenses/.+)$"
PICVIUM_PRIVATE='(^|/)(bin|obj|artifacts|TestResults|__pycache__|\.vs|\.vscode)/|(^|/)\.env|(^|[/.])secrets\.json$|\.(pyc|user|suo|log|tmp|bak|ini|pfx|p12|pem|key|snk)$'

rejected_paths() {
  # Pass the regular expressions verbatim, including literal dots.
  export PICVIUM_ALLOW PICVIUM_PRIVATE
  awk 'BEGIN { allowed = ENVIRON["PICVIUM_ALLOW"]; blocked = tolower(ENVIRON["PICVIUM_PRIVATE"]) }
       NF && ($0 !~ allowed || tolower($0) ~ blocked)'
}
