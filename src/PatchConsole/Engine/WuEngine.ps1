#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Scan', 'Install', 'CbsTail')]
    [string]$Action,

    [string]$Computer = $env:COMPUTERNAME,

    [string]$RequestPath = '',

    [string]$UserName = '',

    [switch]$PasswordStdin
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'

function Write-EngineEvent {
    param([hashtable]$Event)
    $json = ConvertTo-Json -InputObject $Event -Compress -Depth 6
    [Console]::Out.WriteLine('@@' + $json)
}

function Format-RemoteError {
    param([string]$Message)
    if ([string]::IsNullOrWhiteSpace($Message)) { return 'The remote WinRM request failed.' }
    if ($Message -match '<f:Message>(.*?)</f:Message>') { return $Matches[1].Trim() }
    return $Message.Trim()
}

function Test-RemoteAuthFailure {
    param([string]$Message)
    return $Message -match 'Cannot find the computer|Access is denied|Kerberos|authentication|logon failure|user name or password|AccessDenied'
}

function Get-ConnectName {
    param([string]$Name)
    $n = $Name.Trim().TrimStart('\').TrimEnd('.')
    if ($n -match '^\d{1,3}(\.\d{1,3}){3}$') { return $n }
    try {
        $entry = [System.Net.Dns]::GetHostEntry($n)
        if (-not [string]::IsNullOrWhiteSpace($entry.HostName)) { return $entry.HostName }
    }
    catch {
        $err = New-Object System.InvalidOperationException("DNS has no address for $n. WinRM cannot connect until that name resolves.")
        $err.Data['code'] = 'dns'
        throw $err
    }
    return $n
}

function Get-RemoteCredential {
    if ([string]::IsNullOrWhiteSpace($UserName)) { return $null }
    if (-not $PasswordStdin) { throw 'A remote user name was supplied without a password.' }
    $password = [Console]::In.ReadLine()
    if ($null -eq $password) { $password = '' }
    $secure = ConvertTo-SecureString -String $password -AsPlainText -Force
    return New-Object System.Management.Automation.PSCredential($UserName, $secure)
}

function Invoke-RemoteEngine {
    param(
        [string]$ConnectName,
        [string]$ScriptText,
        [string]$RemoteAction,
        [string]$RequestJson,
        $Credential,
        [string]$Authentication
    )

    $invoke = @{
        ComputerName = $ConnectName
        ErrorAction  = 'Stop'
        ArgumentList = @($ScriptText, $RemoteAction, $RequestJson)
        ScriptBlock  = {
            param($RemoteScript, $RemoteActionName, $RemoteRequestJson)
            $enginePath = Join-Path $env:TEMP 'PatchConsole-WuEngine.ps1'
            $requestPath = Join-Path $env:TEMP 'PatchConsole-Install.json'
            Set-Content -LiteralPath $enginePath -Value $RemoteScript -Encoding UTF8
            if ($RemoteActionName -eq 'Install') {
                Set-Content -LiteralPath $requestPath -Value $RemoteRequestJson -Encoding UTF8
            }
            $remoteArgs = @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $enginePath,
                '-Action', $RemoteActionName, '-Computer', $env:COMPUTERNAME
            )
            if ($RemoteActionName -eq 'Install') { $remoteArgs += @('-RequestPath', $requestPath) }
            & powershell.exe @remoteArgs
        }
    }
    if ($null -ne $Credential) { $invoke.Credential = $Credential }
    if (-not [string]::IsNullOrWhiteSpace($Authentication)) { $invoke.Authentication = $Authentication }
    $invoke.AsJob = $true
    $job = Invoke-Command @invoke
    try {
        while ($job.State -eq 'Running' -or $job.State -eq 'NotStarted') {
            foreach ($line in @(Receive-Job -Job $job)) {
                if ($null -eq $line) { continue }
                [Console]::Out.WriteLine([string]$line)
            }
            Start-Sleep -Milliseconds 250
        }
        foreach ($line in @(Receive-Job -Job $job)) {
            if ($null -eq $line) { continue }
            [Console]::Out.WriteLine([string]$line)
        }
        if ($job.State -ne 'Completed') {
            $reason = $null
            if ($job.ChildJobs.Count -gt 0) { $reason = $job.ChildJobs[0].JobStateInfo.Reason }
            if ($null -ne $reason) { throw $reason }
            throw "Remote WinRM job failed on $ConnectName."
        }
    }
    finally {
        Remove-Job -Job $job -Force -ErrorAction SilentlyContinue
    }
}

function Test-LocalComputer {
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) { return $true }
    $n = $Name.Trim().TrimStart('\').TrimEnd('.')
    if ($n -match '^(?i)(localhost|127\.0\.0\.1|::1|\.)$') { return $true }
    if ($n -ieq $env:COMPUTERNAME) { return $true }
    try {
        $fqdn = [System.Net.Dns]::GetHostEntry('localhost').HostName
        if ($n -ieq $fqdn) { return $true }
    }
    catch { }
    return $false
}

function Get-UpdateSource {
    $source = 'Microsoft Update'
    $useMicrosoftUpdate = $true
    try {
        $au = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -ErrorAction SilentlyContinue
        $wu = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -ErrorAction SilentlyContinue
        if ($au -and [int]$au.UseWUServer -eq 1 -and $wu -and $wu.WUServer) {
            $useMicrosoftUpdate = $false
            $source = 'WSUS'
        }
    }
    catch { }
    return [pscustomobject]@{
        Name = $source
        UseMicrosoftUpdate = $useMicrosoftUpdate
    }
}

function Get-MissingUpdates {
    $src = Get-UpdateSource
    $session = New-Object -ComObject Microsoft.Update.Session
    $session.ClientApplicationID = 'PatchConsole'
    $searcher = $session.CreateUpdateSearcher()
    if ($src.UseMicrosoftUpdate) {
        $searcher.ServerSelection = 3
        $searcher.ServiceID = '7971f918-a847-4430-9279-4a52d1efe18d'
    }
    $search = $searcher.Search('IsInstalled=0 and IsHidden=0')
    $items = New-Object System.Collections.Generic.List[object]
    foreach ($update in @($search.Updates)) {
        if ($null -eq $update) { continue }
        $kb = ''
        try {
            if ($update.KBArticleIDs -and $update.KBArticleIDs.Count -gt 0) {
                $kb = 'KB' + [string]$update.KBArticleIDs.Item(0)
            }
        }
        catch { $kb = '' }
        $title = [string]$update.Title
        if (-not $kb -and $title -match '(KB\d+)') { $kb = $Matches[1] }
        if (-not $kb) { $kb = '-' }
        $sizeBytes = 0
        try { $sizeBytes = [int64]$update.MaxDownloadSize } catch { $sizeBytes = 0 }
        $reboot = 'No'
        try {
            $behavior = [int]$update.InstallationBehavior.RebootBehavior
            if ($behavior -eq 1) { $reboot = 'Maybe' }
            elseif ($behavior -ge 2) { $reboot = 'Yes' }
        }
        catch { $reboot = 'No' }
        $severity = 'Unspecified'
        try { if ($update.MsrcSeverity) { $severity = [string]$update.MsrcSeverity } } catch { }
        $released = ''
        try { $released = ([datetime]$update.LastDeploymentChangeTime).ToString('yyyy-MM-dd') } catch { }
        $updateId = ''
        $revision = 0
        try {
            $updateId = [string]$update.Identity.UpdateID
            $revision = [int]$update.Identity.RevisionNumber
        }
        catch { }
        [void]$items.Add([pscustomobject]@{
                Computer   = $env:COMPUTERNAME
                KB         = $kb
                Title      = $title
                SizeBytes  = $sizeBytes
                Reboot     = $reboot
                Severity   = $severity
                Released   = $released
                UpdateID   = $updateId
                Revision   = $revision
                Downloaded = [bool]$update.IsDownloaded
            })
    }
    $pending = $false
    try {
        $sys = New-Object -ComObject Microsoft.Update.SystemInfo
        $pending = [bool]$sys.RebootRequired
    }
    catch { $pending = $false }
    return [pscustomobject]@{
        Source        = $src.Name
        PendingReboot = $pending
        Updates       = @($items.ToArray())
    }
}

function Install-MissingUpdates {
    param([object[]]$Requested)
    $wanted = @{}
    foreach ($item in @($Requested)) {
        if ($null -eq $item) { continue }
        $id = [string]$item.UpdateID
        $rev = 0
        try { $rev = [int]$item.Revision } catch { $rev = 0 }
        if ([string]::IsNullOrWhiteSpace($id)) { continue }
        $wanted[('{0}|{1}' -f $id.ToLowerInvariant(), $rev)] = $true
    }
    if ($wanted.Count -eq 0) { throw 'No update identities were supplied.' }

    $session = New-Object -ComObject Microsoft.Update.Session
    $session.ClientApplicationID = 'PatchConsole'
    $src = Get-UpdateSource
    $searcher = $session.CreateUpdateSearcher()
    if ($src.UseMicrosoftUpdate) {
        $searcher.ServerSelection = 3
        $searcher.ServiceID = '7971f918-a847-4430-9279-4a52d1efe18d'
    }
    $search = $searcher.Search('IsInstalled=0 and IsHidden=0')
    $collection = New-Object -ComObject Microsoft.Update.UpdateColl
    foreach ($update in @($search.Updates)) {
        if ($null -eq $update) { continue }
        $key = ('{0}|{1}' -f ([string]$update.Identity.UpdateID).ToLowerInvariant(), [int]$update.Identity.RevisionNumber)
        if (-not $wanted.ContainsKey($key)) { continue }
        if (-not $update.EulaAccepted) { $update.AcceptEula() }
        [void]$collection.Add($update)
    }
    if ($collection.Count -eq 0) { throw 'None of the selected updates are still offered by Windows Update.' }

    Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Downloading {0} update(s) on {1}." -f $collection.Count, $env:COMPUTERNAME) }
    $downloader = $session.CreateUpdateDownloader()
    $downloader.Updates = $collection
    $downloadResult = $downloader.Download()
    Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Download result code {0}." -f [int]$downloadResult.ResultCode) }

    $results = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $collection.Count; $i++) {
        $update = $collection.Item($i)
        $title = [string]$update.Title
        $one = New-Object -ComObject Microsoft.Update.UpdateColl
        [void]$one.Add($update)
        Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Installing {0}" -f $title) }
        Write-EngineEvent @{ type = 'progress'; percent = [int](($i / [double]$collection.Count) * 100); status = ("Installing {0} of {1}" -f ($i + 1), $collection.Count) }
        $installer = $session.CreateUpdateInstaller()
        $installer.Updates = $one
        $installer.ForceQuiet = $true
        $installResult = $installer.Install()
        $code = [int]$installResult.ResultCode
        $hresult = [int]$installResult.HResult
        $ok = ($code -eq 2 -or $code -eq 3)
        $level = 'Error'
        if ($ok) { $level = 'Success' }
        Write-EngineEvent @{
            type = 'log'
            level = $level
            message = ("{0}: result {1}, HRESULT 0x{2:X8}" -f $title, $code, $hresult)
        }
        [void]$results.Add([pscustomobject]@{
                Computer = $env:COMPUTERNAME
                Title    = $title
                UpdateID = [string]$update.Identity.UpdateID
                Revision = [int]$update.Identity.RevisionNumber
                Result   = $code
                HResult  = $hresult
                Success  = $ok
                Reboot   = [bool]$installResult.RebootRequired
            })
    }
    return @($results.ToArray())
}

function Invoke-LocalAction {
    switch ($Action) {
        'Scan' {
            Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Scanning {0}." -f $env:COMPUTERNAME) }
            $scan = Get-MissingUpdates
            foreach ($update in @($scan.Updates)) {
                Write-EngineEvent @{
                    type       = 'update'
                    computer   = [string]$update.Computer
                    kb         = [string]$update.KB
                    title      = [string]$update.Title
                    sizeBytes  = [int64]$update.SizeBytes
                    reboot     = [string]$update.Reboot
                    severity   = [string]$update.Severity
                    released   = [string]$update.Released
                    updateId   = [string]$update.UpdateID
                    revision   = [int]$update.Revision
                    downloaded = [bool]$update.Downloaded
                }
            }
            Write-EngineEvent @{
                type = 'scanDone'
                computer = $env:COMPUTERNAME
                source = [string]$scan.Source
                pendingReboot = [bool]$scan.PendingReboot
                count = @($scan.Updates).Count
            }
        }
        'Install' {
            if (-not (Test-Path -LiteralPath $RequestPath)) { throw "Install request was not found: $RequestPath" }
            $requested = @(Get-Content -LiteralPath $RequestPath -Raw | ConvertFrom-Json)
            $results = @(Install-MissingUpdates -Requested $requested)
            foreach ($row in $results) {
                Write-EngineEvent @{
                    type = 'installResult'
                    computer = [string]$row.Computer
                    title = [string]$row.Title
                    updateId = [string]$row.UpdateID
                    revision = [int]$row.Revision
                    success = [bool]$row.Success
                    reboot = [bool]$row.Reboot
                    result = [int]$row.Result
                    hresult = [int]$row.HResult
                }
            }
            Write-EngineEvent @{ type = 'installDone'; computer = $env:COMPUTERNAME; count = $results.Count }
        }
        'CbsTail' {
            $path = Join-Path $env:SystemRoot 'Logs\CBS\CBS.log'
            if (-not (Test-Path -LiteralPath $path)) { throw "CBS log was not found: $path" }
            $lines = @(Get-Content -LiteralPath $path -Tail 40 -ErrorAction Stop)
            foreach ($line in $lines) {
                Write-EngineEvent @{ type = 'cbs'; line = [string]$line }
            }
            Write-EngineEvent @{ type = 'cbsDone'; computer = $env:COMPUTERNAME; count = $lines.Count }
        }
    }
}

try {
    $target = $Computer.Trim()
    if (Test-LocalComputer -Name $target) {
        Invoke-LocalAction
        exit 0
    }

    $connectName = Get-ConnectName -Name $target
    $credential = Get-RemoteCredential
    if ($connectName -ine $target) {
        Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Connecting to {0} over WinRM as {1}." -f $target, $connectName) }
    }
    else {
        Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("Connecting to {0} over WinRM." -f $target) }
    }

    $scriptText = Get-Content -LiteralPath $PSCommandPath -Raw
    $requestJson = ''
    if ($Action -eq 'Install') {
        if (-not (Test-Path -LiteralPath $RequestPath)) { throw "Install request was not found: $RequestPath" }
        $requestJson = Get-Content -LiteralPath $RequestPath -Raw
    }

    try {
        if ($null -ne $credential) {
            Invoke-RemoteEngine -ConnectName $connectName -ScriptText $scriptText -RemoteAction $Action -RequestJson $requestJson -Credential $credential -Authentication 'Negotiate'
        }
        else {
            Invoke-RemoteEngine -ConnectName $connectName -ScriptText $scriptText -RemoteAction $Action -RequestJson $requestJson -Credential $null -Authentication ''
        }
    }
    catch {
        $firstError = Format-RemoteError -Message $_.Exception.Message
        if ($null -eq $credential -and (Test-RemoteAuthFailure -Message $firstError)) {
            Write-EngineEvent @{ type = 'log'; level = 'Info'; message = ("{0} did not accept Kerberos with the current account. Retrying WinRM with Negotiate." -f $target) }
            try {
                Invoke-RemoteEngine -ConnectName $connectName -ScriptText $scriptText -RemoteAction $Action -RequestJson $requestJson -Credential $null -Authentication 'Negotiate'
            }
            catch {
                $retryError = Format-RemoteError -Message $_.Exception.Message
                $authError = New-Object System.InvalidOperationException("$target rejected the current Windows account. $retryError")
                $authError.Data['code'] = 'auth'
                throw $authError
            }
        }
        else {
            $code = 'other'
            if (Test-RemoteAuthFailure -Message $firstError) { $code = 'auth' }
            $wrapped = New-Object System.InvalidOperationException($firstError)
            $wrapped.Data['code'] = $code
            throw $wrapped
        }
    }

    exit 0
}
catch {
    $code = 'other'
    if ($_.Exception.Data.Contains('code')) { $code = [string]$_.Exception.Data['code'] }
    elseif ($_.Exception.Message -match 'DNS has no address') { $code = 'dns' }
    Write-EngineEvent @{ type = 'error'; computer = $Computer; code = $code; message = (Format-RemoteError -Message $_.Exception.Message) }
    exit 1
}
