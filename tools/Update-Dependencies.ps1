#Requires -Version 7.2
<#
.SYNOPSIS
    Moves every dependency of the repository to its newest allowed version: NuGet packages,
    GitHub Actions (SHA pins), WiX and Markdig. Used by the monthly workflow
    (.github/workflows/dependency-update.yml) and runnable by hand.

.DESCRIPTION
    What it updates:
      - NuGet:   <PackageReference Version="..."> in every *.csproj under src/ and tests/.
                 On Windows the lock files are regenerated afterwards (dotnet restore
                 --force-evaluate). Never regenerate them on Linux: the ConfigTool graph differs
                 there (see CLAUDE.md).
      - Actions: "uses: owner/repo@<sha>   # vX.Y.Z" in .github/workflows/*.yml. The new SHA is
                 the commit behind the newest release tag.
      - Tools:   the WiX tool version (release.yml) and its extensions (build-installer.ps1),
                 Markdig for the help build (build-help.ps1).
      - .NET:    nothing to change (setup-dotnet uses '10.0.x'); the report shows the newest
                 10.0 release and any newer channel.

    Limits come from tools/dependency-policy.json (maxMajor, skipVersions), each with a reason.
    A newer version that a rule holds back is listed in the report with that reason.

    -Include NonMajor only takes updates within the current major version (for 0.x: within the
    current minor). The workflow commits those to main when build and tests pass. -Include Major
    takes the rest (the newest allowed version, whatever the jump); the workflow proposes those as
    a pull request.

    Only stable, listed versions count. Prereleases and unlisted NuGet versions are ignored.

.PARAMETER Include
    NonMajor, Major (only components whose newest allowed version is a major jump) or All.

.PARAMETER ReportPath
    Markdown report to write. The report also goes to the console.

.PARAMETER NoChangelog
    Do not add an entry under "## Unreleased" in CHANGELOG.md.

.PARAMETER NoRestore
    Do not regenerate the lock files (they are skipped on non-Windows machines anyway).

.PARAMETER DryRun
    Show what would change without touching any file.

.OUTPUTS
    With GITHUB_OUTPUT set: changed=true|false and summary=<one line>.

.EXAMPLE
    .\tools\Update-Dependencies.ps1 -Include NonMajor -DryRun
#>
[CmdletBinding()]
param(
    [ValidateSet('NonMajor', 'Major', 'All')]
    [string] $Include = 'All',
    [string] $ReportPath,
    [switch] $NoChangelog,
    [switch] $NoRestore,
    [switch] $DryRun,
    [string] $RepoRoot = (Split-Path $PSScriptRoot -Parent),
    [string] $PolicyPath
)

$ErrorActionPreference = 'Stop'
if (-not $PolicyPath) { $PolicyPath = Join-Path $RepoRoot 'tools/dependency-policy.json' }
$policy = Get-Content $PolicyPath -Raw | ConvertFrom-Json

# ── Versions ──────────────────────────────────────────────────────────────────
function Test-PlainVersion([string] $v) { $v -match '^v?\d+(\.\d+){0,3}(-[0-9A-Za-z.\-]+)?(\+[0-9A-Za-z.\-]+)?$' }
function Test-Prerelease([string] $v) { ($v -split '\+')[0] -match '-' }

function Get-VersionParts([string] $v) {
    $core = (($v.TrimStart('v', 'V')) -split '[-+]')[0]
    $p = [System.Collections.Generic.List[long]]::new()
    foreach ($x in $core.Split('.')) { $p.Add([long]$x) }
    while ($p.Count -lt 4) { $p.Add(0) }
    , $p
}

# Sortable key; a prerelease sorts below its release.
function Get-SortKey([string] $v) {
    $p = Get-VersionParts $v
    '{0:D12}.{1:D12}.{2:D12}.{3:D12}.{4}' -f $p[0], $p[1], $p[2], $p[3], $(if (Test-Prerelease $v) { '0' } else { '1' })
}

# Major line: "4" for 4.18.2, "0.7" for 0.7.3 (in 0.x a minor bump may break).
function Get-MajorLine([string] $v) {
    $p = Get-VersionParts $v
    if ($p[0] -eq 0) { "0.$($p[1])" } else { "$($p[0])" }
}

function Get-Rule($rules, [string] $name) {
    foreach ($r in @($rules)) {
        if (-not $r) { continue }
        $patterns = @($r.match) + @($r.name) | Where-Object { $_ }
        foreach ($pat in $patterns) { if ($name -like $pat) { return $r } }
    }
    $null
}

function Test-Allowed([string] $v, $rule) {
    if (-not $rule) { return $true }
    if ($null -ne $rule.maxMajor -and (Get-VersionParts $v)[0] -gt [long]$rule.maxMajor) { return $false }
    if ($rule.skipVersions -and ($v.TrimStart('v') -in @($rule.skipVersions))) { return $false }
    $true
}

# Picks the target for one component. Returns $null when nothing is to be done.
#   Target    the version to move to (respecting -Include and the policy), or $null
#   HeldBack  the newest version that is not taken, with the reason
function Select-Update([string] $Current, [string[]] $Available, $Rule) {
    $curKey = Get-SortKey $Current
    $newer = @($Available | Where-Object { (Test-PlainVersion $_) -and -not (Test-Prerelease $_) } |
        Where-Object { (Get-SortKey $_) -gt $curKey } | Sort-Object { Get-SortKey $_ } -Unique)
    if ($newer.Count -eq 0) { return $null }

    $newest  = $newer[-1]
    $allowed = @($newer | Where-Object { Test-Allowed $_ $Rule })
    $line    = Get-MajorLine $Current
    $sameLine = @($allowed | Where-Object { (Get-MajorLine $_) -eq $line })

    $target = switch ($Include) {
        'NonMajor' { if ($sameLine) { $sameLine[-1] } }
        'Major'    { if ($allowed -and (Get-MajorLine $allowed[-1]) -ne $line) { $allowed[-1] } }
        default    { if ($allowed) { $allowed[-1] } }
    }

    $held = $null
    if ($newest -ne $target) {
        $reason =
            if (-not (Test-Allowed $newest $Rule)) { "policy: $($Rule.reason)" }
            elseif ($Include -eq 'NonMajor') { 'major update, proposed separately as a pull request' }
            elseif ($Include -eq 'Major') { $null }   # a non-major update, handled by the NonMajor pass
            else { $null }
        if ($reason) { $held = [pscustomobject]@{ Version = $newest; Reason = $reason } }
    }
    if (-not $target -and -not $held) { return $null }
    [pscustomobject]@{ Target = $target; HeldBack = $held }
}

# ── Sources ───────────────────────────────────────────────────────────────────
$nugetCache = @{}
function Get-NuGetVersions([string] $Id) {
    $key = $Id.ToLowerInvariant()
    if ($nugetCache.ContainsKey($key)) { return $nugetCache[$key] }
    $index = Invoke-RestMethod "https://api.nuget.org/v3/registration5-gz-semver2/$key/index.json"
    $list = [System.Collections.Generic.List[object]]::new()
    foreach ($page in $index.items) {
        $leaves = if ($page.PSObject.Properties['items'] -and $page.items) { $page.items } else { (Invoke-RestMethod $page.'@id').items }
        foreach ($leaf in $leaves) {
            $e = $leaf.catalogEntry
            $listed = -not $e.PSObject.Properties['listed'] -or $e.listed
            $list.Add([pscustomobject]@{
                    Version    = ($e.version -split '\+')[0]
                    Listed     = [bool]$listed
                    Deprecated = [bool]($e.PSObject.Properties['deprecation'] -and $e.deprecation)
                    Vulnerable = [bool]($e.PSObject.Properties['vulnerabilities'] -and $e.vulnerabilities)
                })
        }
    }
    $nugetCache[$key] = $list
    $list
}
function Get-NuGetListedVersions([string] $Id) { @(Get-NuGetVersions $Id | Where-Object Listed | ForEach-Object Version) }

function Invoke-GitHubApi([string] $Path) {
    $h = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28'; 'User-Agent' = 'graphmailer-dependency-update' }
    $token = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } elseif ($env:GH_TOKEN) { $env:GH_TOKEN }
    if ($token) { $h.Authorization = "Bearer $token" }
    Invoke-RestMethod "https://api.github.com/$Path" -Headers $h
}

function Get-TagCommit([string] $Repo, [string] $Tag) {
    $obj = (Invoke-GitHubApi "repos/$Repo/git/ref/tags/$Tag").object
    while ($obj.type -eq 'tag') { $obj = (Invoke-GitHubApi "repos/$Repo/git/tags/$($obj.sha)").object }
    $obj.sha
}

# ── File helpers (keep encoding, BOM and line endings) ───────────────────────
function Read-TextFile([string] $Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    [pscustomobject]@{ Text = [Text.UTF8Encoding]::new($false).GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 })); Bom = $bom }
}
function Write-TextFile([string] $Path, [string] $Text, [bool] $Bom) {
    if ($DryRun) { return }
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($Bom))
}
function Get-RelPath([string] $Path) { [IO.Path]::GetRelativePath($RepoRoot, $Path).Replace('\', '/') }

$updates  = [System.Collections.Generic.List[object]]::new()   # Kind, Name, From, To
$heldBack = [System.Collections.Generic.List[object]]::new()   # Kind, Name, Current, Newest, Reason
$notes    = [System.Collections.Generic.List[string]]::new()

function Add-Result([string] $Kind, [string] $Name, [string] $Current, $Choice) {
    if (-not $Choice) { return }
    if ($Choice.Target) { $updates.Add([pscustomobject]@{ Kind = $Kind; Name = $Name; From = $Current; To = $Choice.Target }) }
    if ($Choice.HeldBack) {
        $heldBack.Add([pscustomobject]@{ Kind = $Kind; Name = $Name; Current = $(if ($Choice.Target) { $Choice.Target } else { $Current }); Newest = $Choice.HeldBack.Version; Reason = $Choice.HeldBack.Reason })
    }
}

# ── 1. NuGet packages ─────────────────────────────────────────────────────────
Write-Host 'NuGet packages ...' -ForegroundColor Cyan
$refPattern = '(?<a><PackageReference\s+Include=")(?<id>[^"]+)(?<b>"\s+Version=")(?<ver>[^"]+)(?<c>")'
$projects = @(Get-ChildItem (Join-Path $RepoRoot 'src'), (Join-Path $RepoRoot 'tests') -Recurse -Filter *.csproj |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })

$current = [ordered]@{}   # id -> lowest version referenced (the one to move from)
foreach ($p in $projects) {
    foreach ($m in [regex]::Matches((Read-TextFile $p.FullName).Text, $refPattern)) {
        $id = $m.Groups['id'].Value; $ver = $m.Groups['ver'].Value
        if (-not (Test-PlainVersion $ver)) { $notes.Add("``$id`` uses the version expression ``$ver`` in $($p.Name); left alone."); continue }
        if (-not $current.Contains($id) -or (Get-SortKey $ver) -lt (Get-SortKey $current[$id])) { $current[$id] = $ver }
    }
}

$nugetTargets = @{}
foreach ($id in $current.Keys) {
    $rule = Get-Rule $policy.nuget $id
    try { $versions = Get-NuGetListedVersions $id }
    catch { $notes.Add("NuGet lookup for ``$id`` failed: $($_.Exception.Message)"); continue }
    $choice = Select-Update $current[$id] $versions $rule
    Add-Result 'NuGet' $id $current[$id] $choice
    if ($choice -and $choice.Target) { $nugetTargets[$id] = $choice.Target }

    $stay = if ($choice -and $choice.Target) { $choice.Target } else { $current[$id] }
    $info = Get-NuGetVersions $id | Where-Object { $_.Version -eq $stay } | Select-Object -First 1
    if ($info -and $info.Deprecated) { $notes.Add("``$id`` $stay is marked **deprecated** on nuget.org.") }
    if ($info -and $info.Vulnerable) { $notes.Add("``$id`` $stay has a **known vulnerability** on nuget.org.") }
}

if ($nugetTargets.Count -gt 0) {
    foreach ($p in $projects) {
        $f = Read-TextFile $p.FullName
        $new = [regex]::Replace($f.Text, $refPattern, {
                param($m)
                $id = $m.Groups['id'].Value
                if ($nugetTargets.ContainsKey($id)) { $m.Groups['a'].Value + $id + $m.Groups['b'].Value + $nugetTargets[$id] + $m.Groups['c'].Value } else { $m.Value }
            })
        if ($new -ne $f.Text) { Write-TextFile $p.FullName $new $f.Bom }
    }
}

# ── 2. GitHub Actions ─────────────────────────────────────────────────────────
Write-Host 'GitHub Actions ...' -ForegroundColor Cyan
$usesPattern = '(?<pre>uses:\s*)(?<repo>[A-Za-z0-9_.\-]+/[A-Za-z0-9_.\-]+)(?<sub>/[^@\s]*)?@(?<sha>[0-9a-f]{40})(?<gap>\s+#\s*)(?<tag>v?\d[0-9A-Za-z.\-]*)'
$workflows = @(Get-ChildItem (Join-Path $RepoRoot '.github/workflows') -Include *.yml, *.yaml -Recurse)

$actions = [ordered]@{}
foreach ($w in $workflows) {
    foreach ($m in [regex]::Matches((Read-TextFile $w.FullName).Text, $usesPattern)) {
        $repo = $m.Groups['repo'].Value
        if (-not $actions.Contains($repo)) { $actions[$repo] = $m.Groups['tag'].Value }
    }
}

$actionTargets = @{}   # repo -> @{ Tag; Sha }
foreach ($repo in $actions.Keys) {
    $cur = $actions[$repo]
    try {
        # Tags of the newest releases (prereleases and drafts excluded), newest first.
        $tags = @(Invoke-GitHubApi "repos/$repo/releases?per_page=50" | Where-Object { -not $_.prerelease -and -not $_.draft } | ForEach-Object tag_name)
    }
    catch { $notes.Add("Release lookup for ``$repo`` failed: $($_.Exception.Message)"); continue }
    $choice = Select-Update $cur $tags (Get-Rule $policy.githubActions $repo)
    if ($choice -and $choice.Target) {
        try { $actionTargets[$repo] = @{ Tag = $choice.Target; Sha = Get-TagCommit $repo $choice.Target } }
        catch { $notes.Add("Could not resolve ``$repo@$($choice.Target)`` to a commit: $($_.Exception.Message)"); continue }
    }
    Add-Result 'Action' $repo $cur $choice
}

if ($actionTargets.Count -gt 0) {
    foreach ($w in $workflows) {
        $f = Read-TextFile $w.FullName
        $new = [regex]::Replace($f.Text, $usesPattern, {
                param($m)
                $t = $actionTargets[$m.Groups['repo'].Value]
                if (-not $t) { return $m.Value }
                $m.Groups['pre'].Value + $m.Groups['repo'].Value + $m.Groups['sub'].Value + '@' + $t.Sha + $m.Groups['gap'].Value + $t.Tag
            })
        if ($new -ne $f.Text) { Write-TextFile $w.FullName $new $f.Bom }
    }
}

# ── 3. Build tools ────────────────────────────────────────────────────────────
Write-Host 'Build tools ...' -ForegroundColor Cyan
$tools = @(
    @{
        Name       = 'wix'; PackageId = 'wix'
        Files      = @(
            @{ Path = '.github/workflows/release.yml'; Pattern = '(dotnet tool install --global wix --version )(\d[0-9A-Za-z.\-]*)' }
            @{ Path = 'build-installer.ps1'; Pattern = '(wixext/)(\d[0-9A-Za-z.\-]*)' })
        # The extensions ship with the same version as the tool; all of them must exist.
        Companions = @('WixToolset.Util.wixext', 'WixToolset.Firewall.wixext', 'WixToolset.Netfx.wixext', 'WixToolset.Bal.wixext')
    }
    @{
        Name  = 'Markdig'; PackageId = 'Markdig'
        Files = @(@{ Path = 'build-help.ps1'; Pattern = '(\$mdVersion = '')(\d[0-9A-Za-z.\-]*)' })
    }
)

foreach ($t in $tools) {
    $first = Read-TextFile (Join-Path $RepoRoot $t.Files[0].Path)
    $m = [regex]::Match($first.Text, $t.Files[0].Pattern)
    if (-not $m.Success) { $notes.Add("Version of $($t.Name) not found in $($t.Files[0].Path)."); continue }
    $cur = $m.Groups[2].Value

    try {
        $versions = Get-NuGetListedVersions $t.PackageId
        if ($t.Companions) {
            foreach ($c in $t.Companions) { $cv = Get-NuGetListedVersions $c; $versions = @($versions | Where-Object { $_ -in $cv }) }
        }
    }
    catch { $notes.Add("NuGet lookup for $($t.Name) failed: $($_.Exception.Message)"); continue }

    $choice = Select-Update $cur $versions (Get-Rule $policy.tools $t.Name)
    Add-Result 'Tool' $t.Name $cur $choice
    if (-not ($choice -and $choice.Target)) { continue }

    $target = $choice.Target
    foreach ($file in $t.Files) {
        $path = Join-Path $RepoRoot $file.Path
        $f = Read-TextFile $path
        $new = [regex]::Replace($f.Text, $file.Pattern, { param($x) if ($x.Groups[2].Value -eq $cur) { $x.Groups[1].Value + $target } else { $x.Value } })
        if ($new -ne $f.Text) { Write-TextFile $path $new $f.Bom }
    }
    if ($t.Name -eq 'wix') {
        $notes.Add("WiX moved to $target. On the dev PC: ``dotnet tool update --global wix --version $target`` and ``wix extension add -g WixToolset.<Util|Firewall|Netfx|Bal>.wixext/$target``.")
    }
}

# ── 4. .NET (report only) ─────────────────────────────────────────────────────
$dotnetLine = $null
try {
    $idx = (Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json').'releases-index'
    $channel = $policy.dotnet.channel
    $mine = $idx | Where-Object 'channel-version' -eq $channel | Select-Object -First 1
    if ($mine) { $dotnetLine = ".NET $channel`: newest runtime $($mine.'latest-runtime'), SDK $($mine.'latest-sdk') (support: $($mine.'support-phase'), ends $($mine.'eol-date')). CI picks it up through ``$channel.x``." }
    foreach ($c in @($idx | Where-Object { [version]$_.'channel-version' -gt [version]$channel -and $_.'support-phase' -eq 'active' })) {
        $heldBack.Add([pscustomobject]@{ Kind = '.NET'; Name = ".NET $($c.'channel-version') ($($c.'release-type'))"; Current = $channel; Newest = $c.'latest-release'; Reason = "policy: $($policy.dotnet.reason)" })
    }
}
catch { $notes.Add(".NET release index not reachable: $($_.Exception.Message)") }

# ── 5. Lock files ─────────────────────────────────────────────────────────────
if ($nugetTargets.Count -gt 0 -and -not $DryRun -and -not $NoRestore) {
    if ($IsWindows) {
        Write-Host 'Regenerating lock files ...' -ForegroundColor Cyan
        dotnet restore (Join-Path $RepoRoot 'GraphMailer.sln') --force-evaluate
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed (exit $LASTEXITCODE)" }
    }
    else {
        $notes.Add('Lock files were NOT regenerated (not on Windows). Run `dotnet restore GraphMailer.sln --force-evaluate` on Windows before committing.')
    }
}

# ── 6. CHANGELOG ──────────────────────────────────────────────────────────────
function Format-Wrapped([string] $Text, [int] $Width = 98, [string] $Indent = '  ') {
    $lines = [System.Collections.Generic.List[string]]::new(); $line = ''
    foreach ($word in $Text -split ' ') {
        if ($line -and ($line.Length + 1 + $word.Length) -gt $Width) { $lines.Add($line); $line = $Indent + $word }
        elseif ($line) { $line += " $word" } else { $line = $word }
    }
    if ($line) { $lines.Add($line) }
    $lines -join "`n"
}

if ($updates.Count -gt 0 -and -not $NoChangelog) {
    $month = (Get-Date).ToString('MMMM yyyy', [Globalization.CultureInfo]::InvariantCulture)
    $part = { param($kind) ($updates | Where-Object Kind -eq $kind | ForEach-Object { "$($_.Name) $($_.From.TrimStart('v')) → $($_.To.TrimStart('v'))" }) -join ', ' }
    $sentences = @()
    $n = & $part 'NuGet'; if ($n) { $sentences += "Packages: $n." }
    $b = @((& $part 'Tool'), (& $part 'Action')) | Where-Object { $_ }
    if ($b) { $sentences += "Build tooling: $($b -join ', ')." }
    $title = if ($Include -eq 'Major') { "Major dependency updates ($month)." } else { "Dependency update ($month)." }
    $entry = Format-Wrapped ("- **$title** " + ($sentences -join ' '))

    $path = Join-Path $RepoRoot 'CHANGELOG.md'
    $f = Read-TextFile $path
    $nl = if ($f.Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $text = $f.Text -replace "`r`n", "`n"
    if ($text -notmatch '(?m)^## Unreleased\s*$') {
        $head = "## Unreleased`n`n### Changed`n`n$entry`n`n"
        $text = ([regex]'(?m)^## ').Replace($text, { param($x) $head + $x.Value }, 1)
    }
    else {
        $start = [regex]::Match($text, '(?m)^## Unreleased\s*$').Index
        $next = [regex]::Match($text.Substring($start + 3), '(?m)^## ')
        $end = if ($next.Success) { $start + 3 + $next.Index } else { $text.Length }
        $section = $text.Substring($start, $end - $start)
        $changed = [regex]::Match($section, '(?m)^### Changed[ \t]*\n\n?')
        $section = if ($changed.Success) {
            $section.Insert($changed.Index + $changed.Length, "$entry`n`n")
        }
        else { $section.TrimEnd() + "`n`n### Changed`n`n$entry`n`n" }
        $text = $text.Substring(0, $start) + $section + $text.Substring($end)
    }
    Write-TextFile $path ($text -replace "`n", $nl) $f.Bom
}

# ── 7. Report ─────────────────────────────────────────────────────────────────
$r = [System.Collections.Generic.List[string]]::new()
$r.Add("## Dependency update ($Include)"); $r.Add('')
if ($updates.Count -gt 0) {
    $r.Add('| Component | Kind | From | To |'); $r.Add('|---|---|---|---|')
    foreach ($u in $updates) { $r.Add("| $($u.Name) | $($u.Kind) | $($u.From) | **$($u.To)** |") }
}
else { $r.Add('Nothing to update.') }
if ($heldBack.Count -gt 0) {
    $r.Add(''); $r.Add('### Held back'); $r.Add('')
    foreach ($g in ($heldBack | Group-Object Reason)) {
        $r.Add("- $($g.Name)")
        foreach ($h in $g.Group) { $r.Add("  - $($h.Name): stays at $($h.Current), newest $($h.Newest)") }
    }
}
if ($dotnetLine -or $notes.Count -gt 0) {
    $r.Add(''); $r.Add('### Notes'); $r.Add('')
    if ($dotnetLine) { $r.Add("- $dotnetLine") }
    foreach ($n in $notes) { $r.Add("- $n") }
}
$report = $r -join "`n"
# In GitHub Actions, failed lookups and other notes also become annotations on the run.
if ($env:GITHUB_ACTIONS -eq 'true') { foreach ($n in $notes) { Write-Host "::warning title=Dependency update::$($n -replace '`', '')" } }
Write-Host ''; Write-Host $report
if ($ReportPath) { Set-Content -Path $ReportPath -Value $report -Encoding utf8 }

if ($env:GITHUB_OUTPUT) {
    $summary = ($updates | ForEach-Object { "$($_.Name) $($_.To.TrimStart('v'))" }) -join ', '
    "changed=$($(if ($updates.Count -gt 0 -and -not $DryRun) { 'true' } else { 'false' }))" | Add-Content $env:GITHUB_OUTPUT
    "summary=$summary" | Add-Content $env:GITHUB_OUTPUT
}
