<#
.SYNOPSIS
    XAML binding path validator (execution plan task G8-1).

.DESCRIPTION
    Report-only static guard that turns silent WPF binding typos into a visible
    signal, as a transition protection while string bindings are still pervasive
    (audit section 4.9 / decision K9: strong-typed OneWayBind covers only 2/64
    Views). A wrong path in a {Binding} fails silently at runtime (WPF only logs
    it to the Output window, invisible in Release).

    How it pairs a View with its ViewModel:
      - a View code-behind declares `: IViewFor<FooViewModel>`; its sibling
        FooView.xaml has FooViewModel as the root DataContext. This is the whole
        codebase's established convention (every View sets DataContext via the
        IViewFor ViewModel property).

    For each such pair it:
      1. collects the VM's bindable member names -- every {get;}/=> property
         declared in ALL files of the VM class (handles partial-class splits from
         task G2-1) plus inherited VM base classes;
      2. extracts every {Binding <path>} root from the View XAML, skipping the
         ones whose target is not the root DataContext:
           - {Binding} with no path (current item)
           - RelativeSource / ElementName / Source= / TemplateBinding / x:Static
           - bindings inside DataTemplate / ControlTemplate / Style regions
             (DataContext switches to the item / TemplatedParent there)
      3. reports binding roots not found on the VM as CANDIDATES.

    It is intentionally advisory, not exact: a real WPF binding resolves against
    the visual/logical tree at runtime, which static text analysis cannot fully
    model. So this NEVER fails the build by default. Curate xaml-binding-allowlist.txt
    for dynamic-but-valid roots (string indexes, attached props, converters that
    re-source); each entry needs a reason, mirroring the dead-code allowlist in
    check-repo-hygiene.ps1. Run with -Fail to promote to a hard gate once the
    candidate list is clean.

    Comments are ASCII-only: PowerShell 5.1 decodes a BOM-less .ps1 with the
    system ANSI codepage, which would mangle non-ASCII text.

.PARAMETER Detailed
    Print every candidate with file + approximate line.

.PARAMETER Fail
    Exit 1 when any candidate remains (off by default).
#>
[CmdletBinding()]
param(
    [switch]$Detailed,
    [switch]$Fail
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path))
$clientRoot = Join-Path $repoRoot 'client'
$allowlistPath = Join-Path $repoRoot 'client\tools\xaml-binding-allowlist.txt'
$excludePattern = '\\(bin|obj|\.vs|publish|Output|packages|TestResults|node_modules)\\'

function Get-ClientFiles {
    param([string[]]$Extensions)
    Get-ChildItem -Path $clientRoot -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $Extensions -contains $_.Extension.ToLowerInvariant() -and $_.FullName -notmatch $excludePattern }
}

Write-Host ''
Write-Host '=== AppFramework XAML binding path validator (report-only) ==='

# ---------------------------------------------------------------------------
# Load all C# once: map every class name -> its combined source text, and
# class name -> its (single) base class, so VM property sets can walk inheritance.
# ---------------------------------------------------------------------------
$csText = @{}          # className -> combined text of all declarations (partials unioned)
$csBase = @{}          # className -> base class name (or $null)
foreach ($f in (Get-ClientFiles -Extensions @('.cs'))) {
    $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    foreach ($m in [regex]::Matches($text, '(?:class|record)\s+(\w+)(?:<[^>]*>)?\s*(?::\s*([\w\.]+))?')) {
        $name = $m.Groups[1].Value
        if (-not $csText.ContainsKey($name)) { $csText[$name] = '' }
        # Union the whole file body for this class; crude but safe for property scan.
        $csText[$name] += "`n" + $text
        $base = $m.Groups[2].Value
        if ($base -and -not $csBase.ContainsKey($name)) { $csBase[$name] = $base }
    }
}

function Get-BindableNames([string]$className) {
    $set = @{}
    $stack = New-Object System.Collections.Stack
    $stack.Push($className)
    $guard = 0
    while ($stack.Count -gt 0 -and $guard -lt 40) {
        $guard++
        $c = $stack.Pop()
        if ($null -eq $c) { continue }
        if (-not $csText.ContainsKey($c)) {
            # base might be an interface or an unknown external type; if known as a key chain, walk
            if ($csBase.ContainsKey($c)) { $stack.Push($csBase[$c]) }
            continue
        }
        $t = $csText[$c]
        # properties: `public/internal [modifiers] <type-with-generics> Name {` or `Name =>`
        foreach ($m in [regex]::Matches($t, '(?:public|internal)\s+(?:static\s+)?(?:readonly\s+)?(?:override\s+)?(?:virtual\s+)?[^=;{}\r\n()]+?\s+(\w+)\s*(?:=>|\{)')) {
            $set[$m.Groups[1].Value] = $true
        }
        # positional/expression fields `public Type Name;`
        foreach ($m in [regex]::Matches($t, '(?:public|internal)\s+(?:static\s+)?(?:readonly\s+)?[\w\.]+(?:<[\w\.,\s>]+>)?\s+(\w+)\s*;')) {
            $set[$m.Groups[1].Value] = $true
        }
        if ($csBase.ContainsKey($c)) { $stack.Push($csBase[$c]) }
    }
    return $set
}

# ---------------------------------------------------------------------------
# Load allowlist: `<VMTypeName>.<root>` or bare `<root>` (applies to all VMs).
# Lines starting with # and blanks ignored. Everything after '#' on a line is a
# trailing comment (reason).
# ---------------------------------------------------------------------------
$allow = @{}
if (Test-Path $allowlistPath) {
    foreach ($line in (Get-Content $allowlistPath -Encoding UTF8)) {
        $v = ($line -split '#')[0].Trim()
        if ([string]::IsNullOrWhiteSpace($v)) { continue }
        $allow[$v] = $true
    }
}

# WPF binding named-argument keywords: if the first token of a binding is one of
# these (i.e. it is `Key=...`), the binding has no positional path.
$keywords = @(
    'Mode','RelativeSource','ElementName','Source','UpdateSourceTrigger','FallbackValue',
    'TargetNullValue','StringFormat','Converter','ConverterParameter','BindingGroupName',
    'NotifyOnSourceUpdated','NotifyOnTargetUpdated','NotifyOnValidationError','ValidatesOnExceptions',
    'ValidatesOnDataErrors','Delay','IsAsync','Path'
)

# Regions (DataTemplate/ControlTemplate/Style) mark bindings whose DataContext is
# NOT the root VM. Return a sorted list of [start,end] char ranges to skip.
function Get-SkipRegions([string]$xaml) {
    $regions = @()
    $opens = New-Object System.Collections.Stack
    $tokRe = [regex]'<(/)?(?:DataTemplate|HierarchicalDataTemplate|ControlTemplate|Style)[\s>]|</(?:DataTemplate|HierarchicalDataTemplate|ControlTemplate|Style)>'
    foreach ($m in $tokRe.Matches($xaml)) {
        $val = $m.Value
        $isClose = $val.StartsWith('</')
        if (-not $isClose) { $opens.Push($m.Index) }
        elseif ($opens.Count -gt 0) {
            $start = $opens.Pop()
            $regions += ,@($start, ($m.Index + $val.Length))
        }
    }
    return $regions
}

# Return the tag name when $idx sits inside an element's OPENING tag (its attribute
# list): the nearest '<' before it, with no '>' between. Returns '' otherwise (the
# binding is inside element content, i.e. normal DataContext scope).
function Get-EnclosingTagName([string]$xaml, [int]$idx) {
    $lt = $xaml.LastIndexOf('<', $idx)
    if ($lt -lt 0) { return '' }
    $gt = $xaml.IndexOf('>', $lt)
    if ($gt -ge 0 -and $gt -lt $idx) { return '' }          # '>' closed the tag before idx -> content scope
    $rest = $xaml.Substring($lt + 1)
    $mt = [regex]::Match($rest, '^/?([A-Za-z_][\w\.:]*)')
    if ($mt.Success) { return $mt.Groups[1].Value }
    return ''
}

$totalViews = 0
$totalBindings = 0
$candidates = @()

# Discover View/VM pairs via IViewFor<VM> in code-behind.
foreach ($f in (Get-ClientFiles -Extensions @('.cs') | Where-Object { $_.Name -like '*.xaml.cs' })) {
    $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    $mv = [regex]::Match($text, 'IViewFor\s*<\s*(\w+)\s*>')
    if (-not $mv.Success) { continue }
    $vmName = $mv.Groups[1].Value

    $xamlPath = $f.FullName -replace '\.xaml\.cs$','.xaml'
    if (-not (Test-Path $xamlPath)) { continue }
    $xaml = [System.IO.File]::ReadAllText($xamlPath, [System.Text.Encoding]::UTF8)

    $totalViews++
    $props = Get-BindableNames $vmName
    $regions = Get-SkipRegions $xaml

    foreach ($m in [regex]::Matches($xaml, '\{Binding\b([\s\S]*?)\}')) {
        $inner = $m.Groups[1].Value.Trim()
        if ([string]::IsNullOrWhiteSpace($inner)) { continue }

        # skip element-scoped / re-sourced bindings
        if ($inner -match 'RelativeSource|ElementName|TemplateBinding|x:Static') { continue }
        if ($inner -match '(^|[,\s])Source\s*=') { continue }

        # in a DataTemplate/ControlTemplate/Style region -> DataContext differs
        $idx = $m.Index
        $inRegion = $false
        foreach ($r in $regions) { if ($idx -ge $r[0] -and $idx -le $r[1]) { $inRegion = $true; break } }
        if ($inRegion) { continue }

        # binding living in the attribute list of a DataGrid*Column element targets the ROW
        # item, not the root VM (columns are outside the visual tree). Skip those, plus the
        # other item-scope attributes.
        $enclosing = Get-EnclosingTagName $xaml $idx
        if ($enclosing -match 'Column$') { continue }
        if ($xaml.Substring(0, $idx) -match '(SortMemberPath|SelectedValuePath|DisplayMemberPath)="[^>]*$') { continue }

        # resolve the path
        $path = $null
        $mp = [regex]::Match($inner, '(?:^|[,\s])Path\s*=\s*([^,\s]+)')
        if ($mp.Success) {
            $path = $mp.Groups[1].Value
        }
        else {
            $first = ($inner -split ',')[0].Trim()
            if ($first -match '=') { continue }                 # a named arg, not a positional path
            $kv = ($first -split '=')[0].Trim()
            if ($keywords -contains $kv) { continue }
            $path = $first
        }
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        if ($path.StartsWith('(')) { continue }                 # property-path syntax

        $root = ($path -split '[\.\[]')[0].Trim()
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $totalBindings++

        if ($props.ContainsKey($root)) { continue }
        if ($allow.ContainsKey("$vmName.$root") -or $allow.ContainsKey($root)) { continue }

        $line = 1 + ([regex]::Matches($xaml.Substring(0, [Math]::Min($idx, $xaml.Length)), "`n")).Count
        $candidates += [pscustomobject]@{
            View     = $f.FullName.Substring($repoRoot.Length + 1)
            VM       = $vmName
            Root     = $root
            Line     = $line
        }
    }
}

Write-Host ("  views paired via IViewFor : " + $totalViews)
Write-Host ("  root-scope bindings checked: " + $totalBindings)

# dedupe (same VM can bind the same root in many places)
$distinct = $candidates | Sort-Object VM, Root -Unique

if ($distinct.Count -eq 0) {
    Write-Host ("  all checked binding roots resolve against their ViewModel")
}
else {
    Write-Host ("  CANDIDATE unresolved binding roots (advisory, not a build failure): " + $distinct.Count)
    if ($Detailed) {
        foreach ($c in $distinct) {
            Write-Host ("    {0}  [{1}] {2}:{3}" -f $c.Root, $c.VM, $c.View, $c.Line)
        }
    }
    Write-Host ("  triage: real typo -> fix the XAML; dynamic/valid -> add '<VM>.<root>' or '<root>' to " + $allowlistPath)
}

Write-Host ''
Write-Host ("=== candidates: " + $distinct.Count + " ===")
if ($Fail -and $distinct.Count -gt 0) { exit 1 }
exit 0
