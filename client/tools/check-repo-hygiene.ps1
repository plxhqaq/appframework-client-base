<#
.SYNOPSIS
    Repository hygiene checks (execution plan task A9).

.DESCRIPTION
    Non-destructive checks that turn several classes of silent drift into a
    reported (and optionally failing) signal. Designed to run both locally and
    in CI; CI currently runs it in report-only mode.

    Checks:
      1. encoding      - source files must be UTF-8 *without* BOM;
                         .ps1/.sln/.iss must be UTF-8 *with* BOM (constraint K6).
      2. csproj-remove - <Compile|Page|None|EmbeddedResource Remove="..."> entries
                         must point at paths that exist (catches A11-class rot).
      3. dead-code     - projects consumed by nobody, and Add* DI extension
                         methods that are never called. This is the check that
                         would have caught the ~1,580 lines of unwired
                         Mqtt/WebApi upload clients (decision R3).
      4. counters      - service-locator usage must not grow (task G7-1).
      5. pack-uri      - every literal /AppFramework.Resources;component/<path> pack URI in
                         code/XAML resolves to a file under the Resources project. Catches the
                         silent failure mode where a resource was deleted or never declared as a
                         Resource (blank image / missing dictionary). Templated ({...}) and font
                         (#fragment) URIs are skipped: their target is only known at runtime.
      6. resx-parity   - the i18n .resx key sets (neutral zh vs en-US) must match.
                         A key in the neutral resource but missing from a satellite silently
                         falls back to Chinese in an otherwise-English UI (task G2-6).

    Comments are ASCII-only on purpose: PowerShell 5.1 decodes a BOM-less .ps1
    using the system ANSI codepage, which mangles non-ASCII text.

.PARAMETER UpdateBaseline
    Rewrite hygiene-baseline.json with the currently measured counters.

.PARAMETER Fail
    Exit with code 1 when any check reports a violation. CI enables this once
    the existing violations are cleaned up; until then it runs report-only.
#>
[CmdletBinding()]
param(
    [switch]$UpdateBaseline,
    [switch]$Fail
)

$ErrorActionPreference = 'Stop'

# Repo root = two levels up from client/tools/
$repoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path))
$scanRoots = @((Join-Path $repoRoot 'client'), (Join-Path $repoRoot 'server'))
$excludePattern = '\\(bin|obj|\.vs|publish|Output|packages|TestResults|node_modules)\\'
$baselinePath = Join-Path $repoRoot 'client\tools\hygiene-baseline.json'

$violations = 0
function Report([string]$section, [string]$message, [bool]$isViolation = $true) {
    if ($isViolation) { $script:violations++ }
    $tag = if ($isViolation) { 'FAIL' } else { 'INFO' }
    Write-Host ("  [{0}] {1}" -f $tag, $message)
}

function Get-SourceFiles {
    param([string[]]$Extensions)
    Get-ChildItem -Path $scanRoots -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $Extensions -contains $_.Extension.ToLowerInvariant() -and $_.FullName -notmatch $excludePattern }
}

function Test-Bom {
    param([System.IO.FileInfo]$File)
    $b = [System.IO.File]::ReadAllBytes($File.FullName)
    return ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)
}

Write-Host ''
Write-Host '=== AppFramework repository hygiene ==='
Write-Host ("repo root: " + $repoRoot)

# ---------------------------------------------------------------------------
# 1. Encoding (constraint K6)
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- 1. encoding ---'
$noBomExts = @('.cs', '.xaml', '.csproj', '.resx', '.razor', '.props', '.targets', '.json', '.css', '.js', '.md')
$bomExts = @('.ps1', '.psm1', '.sln', '.iss')

$badShouldNotHaveBom = @()
foreach ($f in (Get-SourceFiles -Extensions $noBomExts)) {
    if (Test-Bom $f) { $badShouldNotHaveBom += $f.FullName.Substring($repoRoot.Length + 1) }
}
$badShouldHaveBom = @()
foreach ($f in (Get-SourceFiles -Extensions $bomExts)) {
    if (-not (Test-Bom $f)) { $badShouldHaveBom += $f.FullName.Substring($repoRoot.Length + 1) }
}
if ($badShouldNotHaveBom.Count -eq 0 -and $badShouldHaveBom.Count -eq 0) {
    Report 'encoding' 'all source files match the BOM convention' $false
}
else {
    foreach ($p in $badShouldNotHaveBom) { Report 'encoding' ("has BOM but must not: " + $p) }
    foreach ($p in $badShouldHaveBom) { Report 'encoding' ("missing BOM (PS 5.1 / VS / Inno need it): " + $p) }
}

# ---------------------------------------------------------------------------
# 2. csproj Remove= entries pointing at non-existent paths
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- 2. csproj Remove paths ---'
$badRemove = @()
$removeCount = 0
foreach ($f in (Get-SourceFiles -Extensions @('.csproj'))) {
    $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    foreach ($m in [regex]::Matches($text, '<(?:Compile|Page|None|EmbeddedResource)\s+Remove="([^"]+)"')) {
        $removeCount++
        $rel = $m.Groups[1].Value
        # A glob Remove (e.g. "Internationalization\Flags\svg\**\*.svg") is authored on purpose
        # and can't be existence-tested per-file; probe only the static directory prefix up to the
        # first wildcard. A literal Remove is probed as-is. This is what lets the Resources project
        # switch from per-file enumeration to wildcards (task G2-4) without tripping this check.
        $star = $rel.IndexOf('*')
        if ($star -ge 0) {
            $probe = $rel.Substring(0, $star).TrimEnd('\', '/')
        }
        else {
            $probe = $rel
        }
        if ([string]::IsNullOrWhiteSpace($probe)) { continue }
        $full = [System.IO.Path]::GetFullPath((Join-Path $f.DirectoryName $probe))
        if (-not (Test-Path $full)) {
            $badRemove += ($f.Name + '  ->  ' + $rel)
        }
    }
}
if ($badRemove.Count -eq 0) {
    Report 'csproj-remove' ("all " + $removeCount + " Remove entries resolve to existing paths") $false
}
else {
    foreach ($b in $badRemove) { Report 'csproj-remove' ("Remove target does not exist: " + $b) }
}

# ---------------------------------------------------------------------------
# 3. Dead code: unconsumed projects and never-called Add* extensions
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- 3. dead-code audit ---'

$projects = @{}
foreach ($f in (Get-SourceFiles -Extensions @('.csproj'))) {
    $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    $name = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
    # Entry points: an explicit OutputType, the Web SDK (ASP.NET Core projects use
    # Microsoft.NET.Sdk.Web, which implies Exe without declaring OutputType), or a
    # test project (consumed by the test runner, not by any other project).
    $isExe = ($text -match '<OutputType>\s*(WinExe|Exe)\s*</OutputType>') -or
             ($text -match '<Project\s+Sdk="Microsoft\.NET\.Sdk\.Web"') -or
             ($text -match '<IsTestProject>\s*true\s*</IsTestProject>')
    $refs = @()
    foreach ($m in [regex]::Matches($text, '<ProjectReference\s+Include="([^"]+)"')) {
        $refs += [System.IO.Path]::GetFileNameWithoutExtension($m.Groups[1].Value)
    }
    $projects[$name] = [pscustomobject]@{ Name = $name; Path = $f.FullName; IsExe = $isExe; Refs = $refs }
}

# Projects that are intentionally not consumed by anything. Every entry MUST
# carry a reason, otherwise the audit degrades into noise and gets ignored.
# Note: AppFramework.Module.Template itself IS consumed (by its .UI half), so
# only the leaf project needs an entry here.
$unconsumedAllowlist = @{
    'AppFramework.Module.Template.UI' = 'Decision R1: UI half of the sample skeleton used as a starting point for authoring new test modules; deliberately not wired into TestModules.All and deliberately not deleted.'
}

$referenced = @{}
foreach ($p in $projects.Values) { foreach ($r in $p.Refs) { $referenced[$r] = $true } }

$unconsumed = @()
foreach ($p in $projects.Values) {
    if ($p.IsExe) { continue }
    if ($referenced.ContainsKey($p.Name)) { continue }
    $unconsumed += $p.Name
}
if ($unconsumed.Count -eq 0) {
    Report 'dead-code' ("all " + $projects.Count + " library projects are consumed") $false
}
else {
    foreach ($u in ($unconsumed | Sort-Object)) {
        if ($unconsumedAllowlist.ContainsKey($u)) {
            Report 'dead-code' ("allowed unconsumed project: " + $u + " -- " + $unconsumedAllowlist[$u]) $false
        }
        else {
            Report 'dead-code' ("project referenced by nobody (still compiles into the payload): " + $u)
        }
    }
}

# A stale allowlist is itself a finding: it would hide a project that has since
# been wired up, renamed, or deleted.
foreach ($k in $unconsumedAllowlist.Keys) {
    if (-not $projects.ContainsKey($k)) {
        Report 'dead-code' ("allowlist entry refers to a project that no longer exists: " + $k)
    }
    elseif ($referenced.ContainsKey($k)) {
        Report 'dead-code' ("allowlist entry is stale, the project is now referenced: " + $k)
    }
}

# Never-called Add* DI extension methods
$allSource = ''
foreach ($f in (Get-SourceFiles -Extensions @('.cs'))) {
    $allSource += [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
}
$declared = @{}
foreach ($m in [regex]::Matches($allSource, 'public\s+static\s+IServiceCollection\s+(Add[A-Za-z0-9_]+)\s*[<(]')) {
    $declared[$m.Groups[1].Value] = $true
}
$neverCalled = @()
foreach ($name in $declared.Keys) {
    # count call sites: the name followed by '(' or '<', minus the single declaration
    $hits = ([regex]::Matches($allSource, [regex]::Escape($name) + '\s*[<(]')).Count
    if ($hits -le 1) { $neverCalled += $name }
}
if ($neverCalled.Count -eq 0) {
    Report 'dead-code' ("all " + $declared.Count + " Add* DI extensions are called") $false
}
else {
    foreach ($n in ($neverCalled | Sort-Object)) {
        Report 'dead-code' ("Add* DI extension never called: " + $n)
    }
}

# ---------------------------------------------------------------------------
# 4. Counters that must not grow
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- 4. counters (must not grow) ---'

# Counters are scoped to client/ ONLY. Rationale: these metrics track the WPF
# client's specific debt (audit section 8.2) and the G7 ratchet ("only shrink").
# Counting server/ and test/ code makes them meaningless -- using
# GetRequiredService in test bootstrap or in ASP.NET Core composition is normal
# and correct, not the service-locator anti-pattern. The first version of this
# script counted everything and immediately "regressed" 101 -> 108 purely
# because the new test helpers resolve services, which was a false alarm.
# implementation must match that intent: a plain 'client\*' glob also catches
# client\tests\*, which silently counted 24 legitimate test-bootstrap resolves
# (the very false alarm the paragraph above warns about). Exclude client\tests\ so
# the ratchet measures production WPF debt only.
$clientSource = ''
foreach ($f in (Get-SourceFiles -Extensions @('.cs') | Where-Object { $_.FullName -like (Join-Path $repoRoot 'client\*') -and $_.FullName -notmatch '\\client\\tests\\' })) {
    $clientSource += [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
}

$counters = [ordered]@{
    'serviceLocatorCalls' = ([regex]::Matches($clientSource, 'RootServiceProvider|GetRequiredService<')).Count
    'asyncVoid'           = ([regex]::Matches($clientSource, 'async\s+void\s+')).Count
    'syncOverAsync'       = ([regex]::Matches($clientSource, 'GetAwaiter\(\)\.GetResult\(\)')).Count
    'blockingResult'      = ([regex]::Matches($clientSource, '\.Result[;\.\)\,]')).Count
    'xamlStringBindings'  = 0
}
foreach ($f in (Get-SourceFiles -Extensions @('.xaml') | Where-Object { $_.FullName -like (Join-Path $repoRoot 'client\*') })) {
    $t = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    $counters['xamlStringBindings'] += ([regex]::Matches($t, '\{Binding\s')).Count
}

if ($UpdateBaseline) {
    $json = ($counters | ConvertTo-Json)
    [System.IO.File]::WriteAllText($baselinePath, $json, (New-Object System.Text.UTF8Encoding $false))
    Write-Host ("  baseline written to " + $baselinePath)
    foreach ($k in $counters.Keys) { Write-Host ("    {0,-22} {1}" -f $k, $counters[$k]) }
}
elseif (Test-Path $baselinePath) {
    $baseline = Get-Content $baselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($k in $counters.Keys) {
        $now = $counters[$k]
        $old = $baseline.$k
        if ($null -eq $old) { Report 'counters' ("no baseline for " + $k) $false; continue }
        if ($now -gt $old) {
            Report 'counters' ("$k grew: $old -> $now")
        }
        else {
            Report 'counters' ("{0,-22} {1} (baseline {2})" -f $k, $now, $old) $false
        }
    }
}
else {
    Write-Host '  no baseline file found; run with -UpdateBaseline to create one'
    foreach ($k in $counters.Keys) { Write-Host ("    {0,-22} {1}" -f $k, $counters[$k]) }
}

# ---------------------------------------------------------------------------
# 5. pack URI references into AppFramework.Resources must resolve to a file
# ---------------------------------------------------------------------------
# A pack URI (pack://application:,,,/AppFramework.Resources;component/<path>, or the
# relative /AppFramework.Resources;component/<path> form used in XAML) is resolved at
# RUNTIME only; a typo, a deleted file, or a resource never declared as a WPF Resource
# fails silently (blank image / missing dictionary). This static guard verifies every
# literal reference points at an existing file under the Resources project. URIs that
# embed a runtime placeholder ({...}) or a font fragment (#...) are skipped.
Write-Host ''
Write-Host '--- 5. pack-uri resources ---'
$resourcesRoot = Join-Path $repoRoot 'client\AppFramework.Resources'
$packRe = [regex]'AppFramework\.Resources;component/([^"''\s<>]+)'
$packChecked = 0
$packBroken = 0
foreach ($f in (Get-SourceFiles -Extensions @('.cs', '.xaml'))) {
    $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    foreach ($m in $packRe.Matches($text)) {
        $rel = $m.Groups[1].Value
        if ($rel.Contains('{') -or $rel.Contains('}')) { continue }   # runtime-templated (e.g. Flags/svg/{code}.svg)
        if ($rel.Contains('#')) { continue }                          # font fragment (/Icon/#iconfont)
        $rel = $rel.TrimEnd('/')
        $probe = Join-Path $resourcesRoot ($rel -replace '/', '\')
        $packChecked++
        if (-not (Test-Path $probe)) {
            $packBroken++
            Report 'pack-uri' ('broken pack URI reference -> ' + $rel + '  (' + $f.FullName.Substring($repoRoot.Length + 1) + ')')
        }
    }
}
if ($packBroken -eq 0) {
    Report 'pack-uri' ("all " + $packChecked + " literal AppFramework.Resources pack URIs resolve") $false}

# ---------------------------------------------------------------------------
# 6. resx i18n key parity across languages
# ---------------------------------------------------------------------------
# The neutral LanguageResource.resx (zh) is the fallback source; en-US is the only satellite
# assembly (en-GB was retired). ResourceManager resolves a per-culture miss by falling back to the neutral
# (Chinese), so a key present in zh but absent from a satellite renders as Chinese text in an
# otherwise-English UI -- silently. This guard fails when the key sets diverge in either
# direction. It complements the runtime indexer guard (task G2-6), which only catches keys
# missing from *every* language.
Write-Host ''
Write-Host '--- 6. resx i18n key parity ---'
$langDir = Join-Path $repoRoot 'client\AppFramework.Resources\Internationalization\Language'
function Get-ResxKeys([string]$file) {
    $p = Join-Path $langDir $file
    if (-not (Test-Path $p)) { return $null }
    $t = [System.IO.File]::ReadAllText($p, [System.Text.Encoding]::UTF8)
    $set = @{}
    foreach ($m in [regex]::Matches($t, '<data\s+name="([^"]+)"')) { $set[$m.Groups[1].Value] = $true }
    return $set
}
$zhKeys = Get-ResxKeys 'LanguageResource.resx'
if ($null -eq $zhKeys) {
    Report 'resx-parity' 'neutral LanguageResource.resx not found'
}
else {
    $satellites = @('LanguageResource.en-US.resx')
    $parityIssues = 0
    foreach ($s in $satellites) {
        $sKeys = Get-ResxKeys $s
        if ($null -eq $sKeys) { Report 'resx-parity' ("satellite missing: " + $s); $parityIssues++; continue }
        $missing = @()
        foreach ($k in $zhKeys.Keys) { if (-not $sKeys.ContainsKey($k)) { $missing += $k } }
        $extra = @()
        foreach ($k in $sKeys.Keys) { if (-not $zhKeys.ContainsKey($k)) { $extra += $k } }
        foreach ($k in ($missing | Sort-Object)) { Report 'resx-parity' ("$s missing key present in neutral: " + $k); $parityIssues++ }
        foreach ($k in ($extra | Sort-Object)) { Report 'resx-parity' ("$s has key absent from neutral (will never display): " + $k); $parityIssues++ }
    }
    if ($parityIssues -eq 0) {
        Report 'resx-parity' ("key sets match neutral (" + $zhKeys.Count + " keys) across: " + ($satellites -join ', ')) $false
    }
}

# ---------------------------------------------------------------------------
# 7. Literal XAML resource keys used by the four resistance/capacitance modules
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '--- 7. resistance module XAML resource keys ---'
$resistanceModuleRoots = @(
    'client\AppFramework.Module.ResistanceTest.UI',
    'client\AppFramework.Module.InternalResistance.UI',
    'client\AppFramework.Module.Capacitance.UI',
    'client\AppFramework.Module.InsulationResistance.UI',
    'client\AppFramework.Module.EcgResistance.UI'
)
$resourceRefPattern = '\[([A-Za-z0-9_]+)\]'
$resourceRefs = 0
$resourceRefIssues = 0
$enKeys = Get-ResxKeys 'LanguageResource.en-US.resx'
foreach ($moduleRoot in $resistanceModuleRoots) {
    $absoluteModuleRoot = Join-Path $repoRoot $moduleRoot
    if (-not (Test-Path $absoluteModuleRoot)) { continue }
    foreach ($f in (Get-ChildItem -Path $absoluteModuleRoot -Recurse -File -Filter '*.xaml' | Where-Object { $_.FullName -notmatch $excludePattern })) {
        $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        foreach ($m in [regex]::Matches($text, $resourceRefPattern)) {
            $key = $m.Groups[1].Value
            $resourceRefs++
            if ($null -eq $zhKeys -or $null -eq $enKeys -or -not $zhKeys.ContainsKey($key) -or -not $enKeys.ContainsKey($key)) {
                $resourceRefIssues++
                Report 'module-xaml-resource' ("missing bilingual resource key " + $key + " in " + $f.FullName.Substring($repoRoot.Length + 1))
            }
        }
    }
}
if ($resourceRefIssues -eq 0) {
    Report 'module-xaml-resource' ("all " + $resourceRefs + " literal XAML resource references resolve in zh and en-US") $false
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host ("=== violations: " + $violations + " ===")
if ($Fail -and $violations -gt 0) { exit 1 }
exit 0
