#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Observational rollback tests for GraphMailer (analysis only, GitHub runners).

.DESCRIPTION
    Unlike tools/Test-Installer.ps1 this script does not decide pass/fail on most points: it
    records what happens and writes observations.json + observations.md into -ArtifactDir.

    Scenarios
      downgrade        current installed + state (banner, SMTP user with captured password, queued
                       mail) -> setup of the older version over it -> uninstall current, install
                       older -> look at service, config, auth, queue, logs -> upgrade to current again.
      reinstall        current installed + state -> uninstall -> install current again.
      msi-over-bundle  older version via setup.exe (bundle) -> current via the bare MSI
                       -> Programs and Features entries -> uninstall via the bundle.
#>
param(
    [Parameter(Mandatory)] [ValidateSet('downgrade', 'reinstall', 'msi-over-bundle')] [string] $Scenario,
    [Parameter(Mandatory)] [string] $CurrentSetup,
    [Parameter(Mandatory)] [string] $CurrentMsi,
    [Parameter(Mandatory)] [string] $OlderSetup,
    [string] $ArtifactDir = (Join-Path ([IO.Path]::GetTempPath()) 'gm-rollback')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Runs on GitHub Actions runners only (changes the machine).' }
New-Item -ItemType Directory -Path $ArtifactDir -Force | Out-Null

$DataDir    = Join-Path $env:ProgramData 'GraphMailer'
$ConfigFile = Join-Path $DataDir 'config\graphmailer.json'
$User       = 'ci-rollback'
$Password   = 'Ci-' + [Guid]::NewGuid().ToString('N')
$Banner     = 'GraphMailer-RB-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)

$Obs = [System.Collections.Generic.List[object]]::new()
function Note([string] $phase, [string] $what, $value) {
    $text = if ($value -is [string]) { $value } else { ($value | ConvertTo-Json -Depth 5 -Compress) }
    Write-Host ("  [{0}] {1}: {2}" -f $phase, $what, $text)
    $Obs.Add([pscustomobject]@{ phase = $phase; what = $what; value = $value })
}
function Wait-Until([scriptblock] $c, [int] $s, [int] $ms = 500) {
    $d = (Get-Date).AddSeconds($s)
    while ((Get-Date) -lt $d) { try { if (& $c) { return $true } } catch { }; Start-Sleep -Milliseconds $ms }
    return $false
}

function Invoke-Exe([string] $exe, [string[]] $arguments, [string] $label) {
    Write-Host "  running $(Split-Path $exe -Leaf) $($arguments -join ' ')"
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
    return $p.ExitCode
}
function Invoke-Setup([string] $exe, [string] $label, [switch] $Uninstall) {
    $a = @('/quiet', '/norestart', '/log', (Join-Path $ArtifactDir "setup-$label.log"))
    if ($Uninstall) { $a = @('/uninstall') + $a }
    Invoke-Exe $exe $a $label
}
function Invoke-Msi([string] $msi, [string] $label) {
    Invoke-Exe 'msiexec.exe' @('/i', "`"$msi`"", '/qn', '/norestart', '/l*v', "`"$(Join-Path $ArtifactDir "msi-$label.log")`"") $label
}

function Get-Arp {
    @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                       'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSObject.Properties.Name -contains 'DisplayName' -and $_.DisplayName -like 'GraphMailer*' } |
        ForEach-Object { '{0} {1}{2}' -f $_.DisplayName, $_.DisplayVersion, $(if (($_.PSObject.Properties.Name -contains 'SystemComponent') -and $_.SystemComponent -eq 1) { ' (hidden)' } else { '' }) })
}

function Get-State([string] $phase) {
    $svc = Get-CimInstance Win32_Service -Filter "Name='GraphMailer'"
    $exe = if ($svc) { ($svc.PathName -replace '^"([^"]+)".*$', '$1') } else { $null }
    Note $phase 'service' ([ordered]@{
        state = if ($svc) { $svc.State } else { 'not installed' }
        account = if ($svc) { $svc.StartName } else { $null }
        version = if ($exe -and (Test-Path $exe)) { (Get-Item $exe).VersionInfo.FileVersion } else { $null } })
    Note $phase 'programs and features' (Get-Arp)
    if (Test-Path $ConfigFile) {
        $j = Get-Content $ConfigFile -Raw | ConvertFrom-Json -AsHashtable
        $u = if ($j.ContainsKey('Users')) { $j['Users'] | Where-Object { $_['Username'] -eq $User } | Select-Object -First 1 } else { $null }
        $pw = if ($u) { [string]$u['Password'] } else { '' }
        Note $phase 'config' ([ordered]@{
            schema = $j['SchemaVersion']
            banner_kept = ($j.ContainsKey('Smtp') -and $j['Smtp']['Banner'] -eq $Banner)
            password_kind = if (-not $pw) { 'none' } elseif ($pw.StartsWith('PBKDF2$')) { 'hash' } elseif ($pw.StartsWith('ENC[')) { 'encrypted' } else { 'plain/other' } })
    } else { Note $phase 'config' 'graphmailer.json missing' }
    $bk = Join-Path $DataDir 'config\backups'
    Note $phase 'migration backups' @(if (Test-Path $bk) { Get-ChildItem $bk -File | ForEach-Object Name } else { })
    Note $phase 'smtp certificates (CN=GraphMailer SMTP)' @(Get-ChildItem Cert:\LocalMachine\My | Where-Object Subject -eq 'CN=GraphMailer SMTP').Count
    $mail = Join-Path $DataDir 'mail'
    Note $phase 'mail files' ([ordered]@{
        queue = @(Get-ChildItem (Join-Path $mail 'queue') -Filter *.eml -ErrorAction SilentlyContinue).Count
        sent = @(Get-ChildItem (Join-Path $mail 'sent') -Filter *.eml -ErrorAction SilentlyContinue).Count
        failed = @(Get-ChildItem (Join-Path $mail 'failed') -Filter *.eml -ErrorAction SilentlyContinue).Count })
}

# -- SMTP --------------------------------------------------------------------------------------
function Open-Smtp([int] $port, [switch] $Tls) {
    $client = [System.Net.Sockets.TcpClient]::new('127.0.0.1', $port)
    $client.ReceiveTimeout = 30000; $client.SendTimeout = 30000
    $stream = $client.GetStream()
    if ($Tls) {
        $ssl = [System.Net.Security.SslStream]::new($stream, $false, [System.Net.Security.RemoteCertificateValidationCallback] { $true })
        $ssl.AuthenticateAsClient('localhost'); $stream = $ssl
    }
    $r = [IO.StreamReader]::new($stream, [Text.Encoding]::ASCII)
    $w = [IO.StreamWriter]::new($stream, [Text.Encoding]::ASCII); $w.NewLine = "`r`n"; $w.AutoFlush = $true
    $s = [pscustomobject]@{ Client = $client; Reader = $r; Writer = $w; Greeting = $null }
    $s.Greeting = Read-Reply $s
    return $s
}
function Read-Reply($s) {
    $lines = @()
    do { $line = $s.Reader.ReadLine(); if ($null -eq $line) { throw 'closed' }; $lines += $line } while ($line.Length -ge 4 -and $line[3] -eq '-')
    [pscustomobject]@{ Code = [int]$line.Substring(0, 3); Text = ($lines -join ' / ') }
}
function Send-Cmd($s, [string] $c) { $s.Writer.WriteLine($c); Read-Reply $s }
function Close-Smtp($s) { try { $null = Send-Cmd $s 'QUIT' } catch { }; $s.Client.Dispose() }
function Get-Greeting { $s = Open-Smtp 25; try { $s.Greeting.Text } finally { Close-Smtp $s } }
function Test-Auth([string] $pw) {
    $s = Open-Smtp 465 -Tls
    try {
        $null = Send-Cmd $s 'EHLO ci.example.test'
        (Send-Cmd $s ('AUTH PLAIN ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("`0$User`0$pw")))).Code
    } finally { Close-Smtp $s }
}
function Send-Mail([string] $marker) {
    $s = Open-Smtp 25
    try {
        foreach ($c in 'EHLO ci.example.test', 'MAIL FROM:<ci@example.test>', 'RCPT TO:<rcpt@example.test>', 'DATA') { $null = Send-Cmd $s $c }
        $s.Writer.WriteLine("Subject: rollback $marker"); $s.Writer.WriteLine(''); $s.Writer.WriteLine($marker)
        (Send-Cmd $s '.').Code
    } finally { Close-Smtp $s }
}

function Wait-Ready([string] $phase) {
    $up = Wait-Until { (Get-Service GraphMailer -ErrorAction SilentlyContinue).Status -eq 'Running' } 120
    $ports = Wait-Until { [bool](Get-NetTCPConnection -State Listen -LocalPort 25 -ErrorAction SilentlyContinue) -and [bool](Get-NetTCPConnection -State Listen -LocalPort 465 -ErrorAction SilentlyContinue) } 90
    Note $phase 'service running / ports 25+465 listening' "$up / $ports"
    return ($up -and $ports)
}

function Edit-Config([scriptblock] $change) {
    $j = Get-Content $ConfigFile -Raw | ConvertFrom-Json -AsHashtable
    & $change $j
    $j | ConvertTo-Json -Depth 64 | Set-Content $ConfigFile -Encoding utf8
}

function Add-State([string] $phase) {
    Edit-Config {
        param($c)
        $c['Smtp']['Banner'] = $Banner
        $users = if ($c.ContainsKey('Users') -and $c['Users']) { @($c['Users']) } else { @() }
        $c['Users'] = $users + @(@{ Username = $User; DisplayName = 'Rollback test'; Enabled = $true; CaptureNextPassword = $true })
    }
    $ok = Wait-Until { (Test-Auth $Password) -eq 235 } 27 3000
    Note $phase 'armed user accepted' $ok
    $stored = Wait-Until {
        $j = Get-Content $ConfigFile -Raw | ConvertFrom-Json -AsHashtable
        $u = $j['Users'] | Where-Object { $_['Username'] -eq $User } | Select-Object -First 1
        $u -and -not $u['CaptureNextPassword'] -and [string]$u['Password']
    } 30
    Note $phase 'password captured and stored' $stored
    Note $phase 'queue a mail (SMTP reply)' (Send-Mail "state-$phase")
}

function Check-Running([string] $phase) {
    try { Note $phase 'banner marker served' ((Get-Greeting) -like "*$Banner*") } catch { Note $phase 'banner marker served' "error: $($_.Exception.Message)" }
    try { Note $phase 'AUTH with captured password (SMTP code)' (Test-Auth $Password) } catch { Note $phase 'AUTH with captured password' "error: $($_.Exception.Message)" }
    try { Note $phase 'AUTH with wrong password (SMTP code)' (Test-Auth 'definitely-wrong') } catch { Note $phase 'AUTH wrong' "error: $($_.Exception.Message)" }
    try { Note $phase 'new mail accepted (SMTP reply)' (Send-Mail "check-$phase") } catch { Note $phase 'new mail' "error: $($_.Exception.Message)" }
}

function Grep-Logs([string] $phase) {
    $logs = Join-Path $DataDir 'logs'
    $hits = @(Get-ChildItem $logs -Filter *.log -ErrorAction SilentlyContinue |
        Select-String -Pattern 'newer than this build', 'schema v', 'Failed auth', 'decrypt', 'DataProtection', '\[(ERR|FTL)\]' |
        ForEach-Object { "$($_.Filename): $($_.Line)" } | Select-Object -Last 40)
    Note $phase 'log lines of interest' $hits
}

# -- Scenarios ---------------------------------------------------------------------------------
try {
    switch ($Scenario) {
        'downgrade' {
            Note 'install-current' 'exit code' (Invoke-Setup $CurrentSetup 'current')
            $null = Wait-Ready 'install-current'
            Add-State 'install-current'
            Get-State 'install-current'

            Note 'older-over-current' 'exit code (setup of the older version over the newer)' (Invoke-Setup $OlderSetup 'older-over')
            Get-State 'older-over-current'

            Note 'uninstall-current' 'exit code' (Invoke-Setup $CurrentSetup 'current-uninstall' -Uninstall)
            Get-State 'uninstall-current'

            Note 'install-older' 'exit code' (Invoke-Setup $OlderSetup 'older')
            if (Wait-Ready 'install-older') { Start-Sleep 5; Check-Running 'install-older' }
            Get-State 'install-older'
            Grep-Logs 'install-older'

            Note 'reupgrade' 'exit code' (Invoke-Setup $CurrentSetup 'reupgrade')
            if (Wait-Ready 'reupgrade') { Start-Sleep 5; Check-Running 'reupgrade' }
            Get-State 'reupgrade'
            Grep-Logs 'reupgrade'
        }
        'reinstall' {
            Note 'install' 'exit code' (Invoke-Setup $CurrentSetup 'current')
            $null = Wait-Ready 'install'
            Add-State 'install'
            Get-State 'install'
            Note 'uninstall' 'exit code' (Invoke-Setup $CurrentSetup 'uninstall' -Uninstall)
            Get-State 'uninstall'
            Note 'reinstall' 'exit code' (Invoke-Setup $CurrentSetup 'reinstall')
            if (Wait-Ready 'reinstall') { Start-Sleep 5; Check-Running 'reinstall' }
            Get-State 'reinstall'
            Grep-Logs 'reinstall'
        }
        'msi-over-bundle' {
            Note 'older-bundle' 'exit code' (Invoke-Setup $OlderSetup 'older')
            $null = Wait-Ready 'older-bundle'
            Add-State 'older-bundle'
            Get-State 'older-bundle'
            Note 'current-msi' 'exit code' (Invoke-Msi $CurrentMsi 'current')
            if (Wait-Ready 'current-msi') { Start-Sleep 5; Check-Running 'current-msi' }
            Get-State 'current-msi'
            Note 'uninstall-via-older-bundle' 'exit code' (Invoke-Setup $OlderSetup 'older-uninstall' -Uninstall)
            Get-State 'uninstall-via-older-bundle'
        }
    }
}
catch {
    Note 'error' 'aborted' "$($_.Exception.Message) $($_.ScriptStackTrace)"
}
finally {
    $logs = Join-Path $DataDir 'logs'
    if (Test-Path $logs) { Copy-Item $logs (Join-Path $ArtifactDir 'graphmailer-logs') -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $ConfigFile) {
        # Copy without secrets: only the schema version and the kind of each password.
        $j = Get-Content $ConfigFile -Raw | ConvertFrom-Json -AsHashtable
        [ordered]@{ SchemaVersion = $j['SchemaVersion']; Users = @($j['Users'] | ForEach-Object { @{ Username = $_['Username']; Password = ([string]$_['Password']).Split('$')[0].Split('[')[0] } }) } |
            ConvertTo-Json -Depth 5 | Set-Content (Join-Path $ArtifactDir 'config-shape.json')
    }
    $Obs | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $ArtifactDir 'observations.json')
    $md = @("# Rollback scenario: $Scenario", '', '| phase | observation | value |', '|---|---|---|')
    foreach ($o in $Obs) {
        $v = if ($o.value -is [string]) { $o.value } else { $o.value | ConvertTo-Json -Depth 5 -Compress }
        $md += "| $($o.phase) | $($o.what) | $($v -replace '\|', '\|' -replace "`r?`n", ' ') |"
    }
    $md | Set-Content (Join-Path $ArtifactDir 'observations.md')
    if ($env:GITHUB_STEP_SUMMARY) { $md | Add-Content $env:GITHUB_STEP_SUMMARY }
}
