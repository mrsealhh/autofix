<#
.SYNOPSIS
    Bootstrap or validate the GitLab bot used by Autofix.

.DESCRIPTION
    Creates a dedicated GitLab bot user (default) or a group access token,
    adds the bot to a group, validates protected-branch merge permissions,
    optionally configures project webhooks, and prints an autofix.yaml snippet.

    The script never writes the token to disk unless -OutputTokenFile is given.

.PARAMETER GitLabUrl
    Base URL of the GitLab instance, for example https://gitlab.company.com

.PARAMETER AdminToken
    A Personal Access Token with administrator scope. Used to create the bot
    user and its token. In GroupToken mode, a group owner token is enough.

.PARAMETER BotToken
    An existing bot/group/project token. When supplied, the script only
    validates it (no creation).

.PARAMETER GroupPath
    Full group path, for example "ho" or "company/platform/ho".

.PARAMETER Mode
    BotUser (default) creates a dedicated user + PAT. Requires an admin token.
    GroupToken creates a GitLab group access token (requires a group owner token
    and a recent GitLab).
    ProjectTokens creates one project access token per repo. Requires a
    Maintainer PAT on each project and no admin account.

.PARAMETER BotUsername
    Username for the bot user (BotUser mode).

.PARAMETER BotEmail
    Email for the bot user (BotUser mode). Must be unique in GitLab.

.PARAMETER ExpiresInDays
    Token lifetime in days. Default 90.

.PARAMETER WebhookUrl
    Autofix webhook URL, for example https://autofix.company.com/api/hooks/gitlab

.PARAMETER WebhookSecret
    Secret sent as X-Gitlab-Token. Generated when omitted.

.PARAMETER OutputConfigPath
    Optional path for the generated autofix.yaml snippet.

.PARAMETER OutputTokenFile
    Optional path to write the created token. The file ACL is restricted to
    the current user. Only use this on a machine you control.

.PARAMETER DryRun
    Print planned actions without creating users, tokens or webhooks.

.PARAMETER SkipCertificateCheck
    Accept self-signed certificates (internal GitLab). Use with care.

.EXAMPLE
    .\gitlab-bot-bootstrap.ps1 -GitLabUrl https://gitlab.company.com `
      -AdminToken $env:GITLAB_ADMIN_TOKEN -GroupPath ho `
      -BotUsername autofix-bot -BotEmail autofix-bot@company.com

.EXAMPLE
    .\gitlab-bot-bootstrap.ps1 -GitLabUrl https://gitlab.company.com `
      -BotToken $env:GITLAB_BOT_TOKEN -GroupPath ho
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$GitLabUrl,

    [Alias('BootstrapToken')]
    [string]$AdminToken,

    [string]$BotToken,

    [Parameter(Mandatory = $true)]
    [string]$GroupPath,

    [ValidateSet('BotUser', 'GroupToken', 'ProjectTokens')]
    [string]$Mode = 'BotUser',

    [string]$BotUsername = 'autofix-bot',

    [string]$BotName = 'Autofix Bot',

    [string]$BotEmail = 'autofix-bot@example.com',

    [int]$ExpiresInDays = 90,

    [string]$WebhookUrl,

    [string]$WebhookSecret,

    [string]$OutputConfigPath,

    [string]$OutputTokenFile,

    [switch]$DryRun,

    [switch]$SkipCertificateCheck
)

$ErrorActionPreference = 'Stop'
$script:BaseUrl = $GitLabUrl.TrimEnd('/') + '/api/v4'
$script:CreatedToken = $null
$script:CreatedTokenMap = @{}

function Write-Step {
    param([string]$Message)
    Write-Host ""
    Write-Host ("==> " + $Message) -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host ("  [OK] " + $Message) -ForegroundColor Green
}

function Write-Warn {
    param([string]$Message)
    Write-Host ("  [WARN] " + $Message) -ForegroundColor Yellow
}

function Write-Info {
    param([string]$Message)
    Write-Host ("  " + $Message)
}

function Invoke-GitLab {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Path,
        [object]$Body = $null,
        [Parameter(Mandatory = $true)][string]$Token
    )

    $uri = $script:BaseUrl + $Path
    $headers = @{ 'PRIVATE-TOKEN' = $Token }
    $requestArgs = @{
        Method      = $Method
        Uri         = $uri
        Headers     = $headers
        TimeoutSec  = 60
        ErrorAction = 'Stop'
    }
    if ($SkipCertificateCheck -and $PSVersionTable.PSVersion.Major -ge 6) {
        $requestArgs['SkipCertificateCheck'] = $true
    }
    if ($null -ne $Body) {
        $requestArgs['ContentType'] = 'application/json'
        $requestArgs['Body'] = ($Body | ConvertTo-Json -Depth 10)
    }

    try {
        return Invoke-RestMethod @requestArgs
    }
    catch {
        $response = $_.Exception.Response
        if ($null -ne $response) {
            $status = [int]$response.StatusCode
            $detail = ''
            $stream = $response.GetResponseStream()
            if ($null -ne $stream) {
                $reader = New-Object System.IO.StreamReader($stream)
                $detail = $reader.ReadToEnd()
                $reader.Dispose()
            }
            throw ("GitLab API {0} {1} failed: HTTP {2} {3}" -f $Method, $Path, $status, $detail)
        }
        throw
    }
}

function New-RandomSecret {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $hex = ''
    foreach ($b in $bytes) { $hex += $b.ToString('x2') }
    return $hex
}

function Get-BotIdByUsername {
    param([string]$Username, [string]$Token)
    $encoded = [uri]::EscapeDataString($Username)
    $raw = Invoke-GitLab -Method GET -Path ("/users?username=" + $encoded) -Token $Token
    if ($null -eq $raw) { return 0 }
    $users = @($raw)
    if ($users.Count -gt 0 -and $null -ne $users[0]) { return [int]$users[0].id }
    return 0
}

function Ensure-BotUser {
    param([string]$Admin, [string]$Username, [string]$Name, [string]$Email)

    Write-Step ("Ensuring bot user '" + $Username + "'")
    $existingId = Get-BotIdByUsername -Username $Username -Token $Admin
    if ($existingId -gt 0) {
        Write-Ok ("Bot user already exists, id=" + $existingId)
        return $existingId
    }

    if ($DryRun) {
        Write-Warn "DryRun: would create bot user"
        return 0
    }

    $body = @{
        username              = $Username
        name                  = $Name
        email                 = $Email
        bot                   = $true
        skip_confirmation     = $true
        force_random_password = $true
        can_create_group      = $false
        projects_limit        = 0
    }
    $user = Invoke-GitLab -Method POST -Path '/users' -Body $body -Token $Admin
    Write-Ok ("Created bot user, id=" + $user.id)
    return [int]$user.id
}

function New-BotPersonalAccessToken {
    param([string]$Admin, [int]$UserId, [string]$Name, [int]$Days)

    Write-Step "Creating personal access token (scope: api)"
    if ($DryRun) {
        Write-Warn "DryRun: would create a personal access token"
        return $null
    }

    $expires = (Get-Date).ToUniversalTime().AddDays($Days).ToString('yyyy-MM-dd')
    $body = @{
        name       = $Name + '-' + (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
        scopes     = @('api')
        expires_at = $expires
    }
    $pat = Invoke-GitLab -Method POST -Path ("/users/" + $UserId + "/personal_access_tokens") -Body $body -Token $Admin
    Write-Ok ("Created token '" + $pat.name + "', expires " + $expires)
    return $pat.token
}

function New-GroupAccessToken {
    param([string]$Token, [int]$GroupId, [string]$Name, [int]$Days)

    Write-Step "Creating group access token (scope: api, role: Maintainer)"
    if ($DryRun) {
        Write-Warn "DryRun: would create a group access token"
        return $null
    }

    $expires = (Get-Date).ToUniversalTime().AddDays($Days).ToString('yyyy-MM-dd')
    $body = @{
        name         = $Name + '-' + (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
        scopes       = @('api')
        access_level = 40
        expires_at   = $expires
    }
    $pat = Invoke-GitLab -Method POST -Path ("/groups/" + $GroupId + "/access_tokens") -Body $body -Token $Token
    Write-Ok ("Created group token '" + $pat.name + "', expires " + $expires)
    return $pat.token
}

function Add-BotToGroup {
    param([string]$Admin, [int]$GroupId, [int]$UserId, [string]$Username)

    Write-Step "Ensuring bot is a Maintainer of the group"
    if ($UserId -le 0) {
        Write-Warn "No user id available; skipping membership update"
        return
    }

    $encoded = [uri]::EscapeDataString($Username)
    $raw = Invoke-GitLab -Method GET -Path ("/groups/" + $GroupId + "/members/all?query=" + $encoded) -Token $Admin
    $members = @()
    if ($null -ne $raw) { $members = @($raw) }

    foreach ($member in $members) {
        if ([int]$member.id -eq $UserId) {
            if ([int]$member.access_level -ge 40) {
                Write-Ok ("Already a member (access_level=" + $member.access_level + ")")
                return
            }
            if ($DryRun) {
                Write-Warn ("DryRun: would upgrade access_level " + $member.access_level + " to 40")
                return
            }
            $body = @{ access_level = 40 }
            Invoke-GitLab -Method PUT -Path ("/groups/" + $GroupId + "/members/" + $UserId) -Body $body -Token $Admin | Out-Null
            Write-Ok ("Upgraded access_level " + $member.access_level + " to 40")
            return
        }
    }

    if ($DryRun) {
        Write-Warn "DryRun: would add bot to group as Maintainer"
        return
    }

    $body = @{ user_id = $UserId; access_level = 40 }
    Invoke-GitLab -Method POST -Path ("/groups/" + $GroupId + "/members") -Body $body -Token $Admin | Out-Null
    Write-Ok "Added to group as Maintainer"
}

function Get-AllGroupProjects {
    param([string]$Token, [int]$GroupId)

    $result = @()
    $page = 1
    do {
        $path = "/groups/" + $GroupId + "/projects?include_subgroups=true&per_page=100&page=" + $page
        $raw = Invoke-GitLab -Method GET -Path $path -Token $Token
        $batch = @()
        if ($null -ne $raw) { $batch = @($raw) }
        if ($batch.Count -eq 0) { break }
        $result += $batch
        $page = $page + 1
    } while ($batch.Count -eq 100)
    return $result
}

function Test-ProtectedBranches {
    param([string]$Token, [int]$ProjectId, [string]$ProjectPath, [int]$BotAccessLevel)

    $branches = @(Invoke-GitLab -Method GET -Path ("/projects/" + $ProjectId + "/protected_branches") -Token $Token)
    if ($branches.Count -eq 0) {
        Write-Warn ($ProjectPath + ": no protected branches; auto-merge may be too permissive")
        return
    }

    foreach ($branch in $branches) {
        $levels = @()
        foreach ($entry in @($branch.allow_to_merge)) {
            if ($null -eq $entry) { continue }
            if ($entry -is [System.ValueType]) { $levels += [int]$entry }
            else { $levels += [int]$entry.access_level }
        }
        $canMerge = $false
        if ($levels.Count -eq 0) {
            if ($BotAccessLevel -ge 40) { $canMerge = $true }
        }
        elseif ($levels -contains $BotAccessLevel) {
            $canMerge = $true
        }
        elseif ($BotAccessLevel -ge 50) {
            $canMerge = $true
        }
        elseif ($BotAccessLevel -ge 40 -and ($levels -contains 40)) {
            $canMerge = $true
        }

        if ($canMerge) {
            if ($levels.Count -eq 0) {
                Write-Ok ($ProjectPath + " [" + $branch.name + "]: bot can merge (default Maintainer)")
            }
            else {
                Write-Ok ($ProjectPath + " [" + $branch.name + "]: bot can merge")
            }
        }
        else {
            Write-Warn ($ProjectPath + " [" + $branch.name + "]: bot access level " + $BotAccessLevel + " not in allow_to_merge " + ($levels -join ','))
        }
    }
}

function Set-ProjectWebhook {
    param(
        [string]$Token,
        [int]$ProjectId,
        [string]$ProjectPath,
        [string]$Url,
        [string]$Secret
    )

    $hooks = @(Invoke-GitLab -Method GET -Path ("/projects/" + $ProjectId + "/hooks") -Token $Token)
    $existing = $null
    foreach ($hook in $hooks) {
        if ($hook.url -eq $Url) { $existing = $hook; break }
    }

    $body = @{
        url                      = $Url
        token                    = $Secret
        push_events              = $true
        merge_request_events     = $true
        pipeline_events          = $true
        note_events              = $true
        enable_ssl_verification  = ($Url -like 'https://*')
    }

    if ($DryRun) {
        if ($null -eq $existing) { Write-Warn ($ProjectPath + ": DryRun would create webhook") }
        else { Write-Warn ($ProjectPath + ": DryRun would update webhook id=" + $existing.id) }
        return
    }

    if ($null -eq $existing) {
        Invoke-GitLab -Method POST -Path ("/projects/" + $ProjectId + "/hooks") -Body $body -Token $Token | Out-Null
        Write-Ok ($ProjectPath + ": webhook created")
    }
    else {
        Invoke-GitLab -Method PUT -Path ("/projects/" + $ProjectId + "/hooks/" + $existing.id) -Body $body -Token $Token | Out-Null
        Write-Ok ($ProjectPath + ": webhook updated")
    }
}

function Save-TextFile {
    param([string]$Path, [string]$Content)
    $full = [System.IO.Path]::GetFullPath($Path)
    $dir = [System.IO.Path]::GetDirectoryName($full)
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($full, $Content, $utf8)
    return $full
}

function Get-SecretSlug {
    param([string]$Text)
    $slug = $Text.ToLowerInvariant()
    $slug = $slug -replace '[^a-z0-9]+', '-'
    return $slug.Trim('-')
}

function Invoke-ProjectTokensMode {
    param(
        [string]$BootstrapToken,
        [object]$Group,
        [object[]]$Projects
    )

    Write-Step "Creating project access tokens (role: Maintainer, scope: api)"
    $tokenMap = @{}
    $expires = (Get-Date).ToUniversalTime().AddDays($ExpiresInDays).ToString('yyyy-MM-dd')

    foreach ($project in $Projects) {
        $path = [string]$project.path_with_namespace
        Write-Info ("- " + $path)
        $token = $null

        if ($DryRun) {
            Write-Warn "  DryRun: would create a project access token"
        }
        else {
            $body = @{
                name         = $BotUsername + '-' + (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
                scopes       = @('api')
                access_level = 40
                expires_at   = $expires
            }
            $pat = Invoke-GitLab -Method POST -Path ("/projects/" + $project.id + "/access_tokens") -Body $body -Token $BootstrapToken
            $token = $pat.token
            $tokenMap[$path] = $token
            $script:CreatedTokenMap[$path] = $token
            Write-Ok ("  created, expires " + $expires)
        }

        $checkToken = $BootstrapToken
        if (-not [string]::IsNullOrWhiteSpace($token)) { $checkToken = $token }
        Test-ProtectedBranches -Token $checkToken -ProjectId ([int]$project.id) -ProjectPath $path -BotAccessLevel 40

        if (-not [string]::IsNullOrWhiteSpace($WebhookUrl)) {
            Set-ProjectWebhook -Token $checkToken -ProjectId ([int]$project.id) -ProjectPath $path -Url $WebhookUrl -Secret $WebhookSecret
        }
    }

    Write-Step "autofix.yaml snippet"
    $config = @()
    $config += "scm:"
    $config += "  default: gitlab"
    $config += "  providers:"
    $config += "    gitlab:"
    $config += ("      baseUrl: " + $GitLabUrl.TrimEnd('/'))
    $config += "      api: v4"
    $config += ("      group: " + $Group.full_path)
    $config += "      mode: project-tokens"
    $config += "      tokens:"
    foreach ($project in (@($Projects) | Sort-Object path_with_namespace)) {
        $ref = "secret:gitlab-" + (Get-SecretSlug ([string]$project.path_with_namespace))
        $config += ("        " + $project.path_with_namespace + ": " + $ref)
    }
    if (-not [string]::IsNullOrWhiteSpace($WebhookUrl)) {
        $config += "      webhookSecretRef: secret:gitlab-hook-secret"
    }
    $configText = $config -join [Environment]::NewLine
    Write-Host $configText

    if (-not [string]::IsNullOrWhiteSpace($OutputConfigPath)) {
        $saved = Save-TextFile -Path $OutputConfigPath -Content ($configText + [Environment]::NewLine)
        Write-Ok ("Config snippet written to " + $saved)
    }

    Write-Step "Created project tokens"
    if ($tokenMap.Count -eq 0) {
        Write-Warn "No token created (DryRun or all projects failed)."
    }
    elseif (-not [string]::IsNullOrWhiteSpace($OutputTokenFile)) {
        if ($tokenMap.Count -eq 1) {
            $only = @($tokenMap.Values)[0]
            $savedToken = Save-TextFile -Path $OutputTokenFile -Content $only
        }
        else {
            $json = $tokenMap | ConvertTo-Json -Depth 5
            $savedToken = Save-TextFile -Path $OutputTokenFile -Content $json
        }
        if ($env:OS -eq 'Windows_NT') {
            & icacls $savedToken /inheritance:r /grant:r ("${env:USERNAME}:(R,W)") | Out-Null
        }
        else {
            & chmod 600 $savedToken
        }
        Write-Ok ("Tokens written to " + $savedToken + " (current user only)")
    }
    else {
        Write-Warn "Copy these tokens now. They will not be shown again."
        foreach ($key in ($tokenMap.Keys | Sort-Object)) {
            Write-Host ("  " + $key + " = " + $tokenMap[$key]) -ForegroundColor Magenta
        }
    }
}

# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

try {
    if ([Net.ServicePointManager]::SecurityProtocol -notmatch 'Tls12') {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    }

    if ($SkipCertificateCheck -and $PSVersionTable.PSVersion.Major -lt 6) {
        Write-Warn "SkipCertificateCheck enabled for Windows PowerShell (self-signed GitLab)"
        [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
    }

    if ([string]::IsNullOrWhiteSpace($AdminToken) -and [string]::IsNullOrWhiteSpace($BotToken)) {
        throw "Provide -AdminToken (to create) or -BotToken (to validate)."
    }

    Write-Step ("GitLab: " + $GitLabUrl)
    Write-Info ("Mode: " + $(if ($BotToken) { 'ValidateOnly' } else { $Mode }))
    Write-Info ("Group: " + $GroupPath)

    # 1. Resolve the group with whichever token we have.
    $bootstrapToken = $AdminToken
    if ([string]::IsNullOrWhiteSpace($bootstrapToken)) { $bootstrapToken = $BotToken }

    $encodedGroup = [uri]::EscapeDataString($GroupPath)
    $group = Invoke-GitLab -Method GET -Path ("/groups/" + $encodedGroup) -Token $bootstrapToken
    Write-Ok ("Group resolved: " + $group.full_path + " (id=" + $group.id + ")")

    # 1b. ProjectTokens mode: no admin required, but the bootstrap user must be
    # a Maintainer on each project. Creates one project access token per repo.
    if ($Mode -eq 'ProjectTokens' -and [string]::IsNullOrWhiteSpace($BotToken)) {
        if ([string]::IsNullOrWhiteSpace($AdminToken)) {
            throw "ProjectTokens mode requires -AdminToken/-BootstrapToken (a Maintainer PAT)."
        }
        $operator = Invoke-GitLab -Method GET -Path '/user' -Token $AdminToken
        Write-Info ("Bootstrap user: " + $operator.username)
        if (-not [string]::IsNullOrWhiteSpace($WebhookUrl) -and [string]::IsNullOrWhiteSpace($WebhookSecret)) {
            $WebhookSecret = New-RandomSecret
        }
        $projects = @(Get-AllGroupProjects -Token $AdminToken -GroupId ([int]$group.id))
        Write-Ok ("Found " + $projects.Count + " project(s)")
        Invoke-ProjectTokensMode -BootstrapToken $AdminToken -Group $group -Projects $projects
        if (-not [string]::IsNullOrWhiteSpace($WebhookSecret)) {
            Write-Step "Webhook secret"
            Write-Warn "Store this as secret:gitlab-hook-secret."
            Write-Host ("  " + $WebhookSecret) -ForegroundColor Magenta
        }
        return
    }

    # 2. Create or validate the bot identity.
    $botId = 0
    if (-not [string]::IsNullOrWhiteSpace($AdminToken) -and [string]::IsNullOrWhiteSpace($BotToken)) {
        $adminMe = Invoke-GitLab -Method GET -Path '/user' -Token $AdminToken
        if (-not $adminMe.is_admin) {
            Write-Warn ("AdminToken belongs to '" + $adminMe.username + "' (is_admin=false); user creation may fail. GroupToken mode may be required.")
        }

        if ($Mode -eq 'BotUser') {
            $botId = Ensure-BotUser -Admin $AdminToken -Username $BotUsername -Name $BotName -Email $BotEmail
            $token = New-BotPersonalAccessToken -Admin $AdminToken -UserId $botId -Name $BotUsername -Days $ExpiresInDays
            if (-not [string]::IsNullOrWhiteSpace($token)) { $BotToken = $token; $script:CreatedToken = $token }
        }
        else {
            $token = New-GroupAccessToken -Token $AdminToken -GroupId ([int]$group.id) -Name $BotUsername -Days $ExpiresInDays
            if (-not [string]::IsNullOrWhiteSpace($token)) { $BotToken = $token; $script:CreatedToken = $token }
        }

        if ($Mode -eq 'BotUser' -and -not [string]::IsNullOrWhiteSpace($BotToken)) {
            Add-BotToGroup -Admin $AdminToken -GroupId ([int]$group.id) -UserId $botId -Username $BotUsername
        }
        elseif ($Mode -eq 'GroupToken') {
            Write-Info "Group access tokens are added to the group automatically."
        }
    }

    if ([string]::IsNullOrWhiteSpace($BotToken)) {
        Write-Warn "No bot token available (DryRun). Group and project checks will use the bootstrap token."
        $BotToken = $bootstrapToken
    }

    # 3. Validate the bot token and identity.
    Write-Step "Validating bot token"
    $botMe = Invoke-GitLab -Method GET -Path '/user' -Token $BotToken
    Write-Ok ("Token valid for user '" + $botMe.username + "' (id=" + $botMe.id + ")")
    if ($botMe.username -ne $BotUsername) {
        Write-Info ("Token user is '" + $botMe.username + "' (expected for GroupToken mode)")
    }

    # 4. Group membership / access level.
    $botAccessLevel = 0
    $encodedMember = [uri]::EscapeDataString($botMe.username)
    $rawMembers = Invoke-GitLab -Method GET -Path ("/groups/" + $group.id + "/members/all?query=" + $encodedMember) -Token $BotToken
    $members = @()
    if ($null -ne $rawMembers) { $members = @($rawMembers) }
    foreach ($member in $members) {
        if ([int]$member.id -eq [int]$botMe.id) { $botAccessLevel = [int]$member.access_level; break }
    }
    $roleName = 'level ' + $botAccessLevel
    if ($botAccessLevel -ge 50) { $roleName = 'Owner' }
    elseif ($botAccessLevel -ge 40) { $roleName = 'Maintainer' }
    elseif ($botAccessLevel -ge 30) { $roleName = 'Developer' }

    if ($botAccessLevel -ge 40) {
        Write-Ok ("Group access level: " + $botAccessLevel + " (" + $roleName + ")")
    }
    else {
        Write-Warn ("Group access level: " + $botAccessLevel + " (" + $roleName + "; needs 40 for merge)")
    }

    # 5. Projects, protected branches, webhooks.
    Write-Step "Checking projects in group"
    $projects = @(Get-AllGroupProjects -Token $BotToken -GroupId ([int]$group.id))
    Write-Ok ("Found " + $projects.Count + " project(s)")

    foreach ($project in $projects) {
        Write-Info ("- " + $project.path_with_namespace + " (id=" + $project.id + ", default=" + $project.default_branch + ")")
        Test-ProtectedBranches -Token $BotToken -ProjectId ([int]$project.id) -ProjectPath $project.path_with_namespace -BotAccessLevel $botAccessLevel

        if (-not [string]::IsNullOrWhiteSpace($WebhookUrl)) {
            if ([string]::IsNullOrWhiteSpace($WebhookSecret)) { $WebhookSecret = New-RandomSecret }
            Set-ProjectWebhook -Token $BotToken -ProjectId ([int]$project.id) -ProjectPath $project.path_with_namespace -Url $WebhookUrl -Secret $WebhookSecret
        }
    }

    # 6. Output the config snippet.
    Write-Step "autofix.yaml snippet"
    $config = @()
    $config += "scm:"
    $config += "  default: gitlab"
    $config += "  providers:"
    $config += "    gitlab:"
    $config += ("      baseUrl: " + $GitLabUrl.TrimEnd('/'))
    $config += "      api: v4"
    $config += ("      botUser: " + $botMe.username)
    $config += ("      group: " + $group.full_path)
    $config += "      tokenRef: secret:gitlab-bot"
    if (-not [string]::IsNullOrWhiteSpace($WebhookUrl)) {
        $config += "      webhookSecretRef: secret:gitlab-hook-secret"
    }
    $configText = $config -join [Environment]::NewLine
    Write-Host $configText

    if (-not [string]::IsNullOrWhiteSpace($OutputConfigPath)) {
        $saved = Save-TextFile -Path $OutputConfigPath -Content ($configText + [Environment]::NewLine)
        Write-Ok ("Config snippet written to " + $saved)
    }

    # 7. Output the created token (once).
    if (-not [string]::IsNullOrWhiteSpace($script:CreatedToken)) {
        Write-Step "Created token"
        if (-not [string]::IsNullOrWhiteSpace($OutputTokenFile)) {
            $savedToken = Save-TextFile -Path $OutputTokenFile -Content $script:CreatedToken
            if ($env:OS -eq 'Windows_NT') {
                & icacls $savedToken /inheritance:r /grant:r ("${env:USERNAME}:(R,W)") | Out-Null
            }
            else {
                & chmod 600 $savedToken
            }
            Write-Ok ("Token written to " + $savedToken + " (current user only)")
        }
        else {
            Write-Warn "Copy this token now. It will not be shown again."
            Write-Host ("  " + $script:CreatedToken) -ForegroundColor Magenta
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($WebhookSecret)) {
        Write-Step "Webhook secret"
        Write-Warn "Store this as secret:gitlab-hook-secret (generated if you did not provide one)."
        Write-Host ("  " + $WebhookSecret) -ForegroundColor Magenta
    }

    Write-Step "Done"
    Write-Info "Next: store the token in the server secret store, then run 'autofix gitlab doctor'."
}
catch {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
