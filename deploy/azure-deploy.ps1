<#
.SYNOPSIS
    Publishes FunSend to Azure App Service with an Azure SQL database.

.DESCRIPTION
    Creates every resource the public demo needs and deploys the current
    working tree to it. Safe to run again: each step checks whether the
    resource already exists, so a second run only redeploys the code.

    Azure is the host this project is written for. The assignment requires MS
    SQL Server, and Azure SQL Database is the only managed SQL Server a
    student account can get for nothing -- every other free host (Render,
    Railway, Fly.io) offers PostgreSQL only, which would mean changing the
    data provider and rewriting the T-SQL script the documentation hands in.

    The two passwords this needs are generated here and written to
    deploy/.secrets.txt, which git ignores. They are never typed in.

.PARAMETER AppName
    The site name. It becomes https://<AppName>.azurewebsites.net, so it has
    to be unused across the whole of Azure. Lower-case letters, digits, dashes.

.EXAMPLE
    ./deploy/azure-deploy.ps1 -AppName funsend-demo-hhp
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-z0-9][a-z0-9-]{2,38}[a-z0-9]$')]
    [string]$AppName,

    [string]$ResourceGroup = 'funsend-rg',

    # West Europe is the closest region to Bulgaria that carries both the free
    # App Service plan and the free Azure SQL offer.
    [string]$Location = 'westeurope',

    [string]$SqlServerName = "$AppName-sql",

    [string]$DatabaseName = 'FunSend',

    [string]$SqlAdminUser = 'funsendadmin',

    # Pass -SkipInfrastructure on a later run to redeploy the code only.
    [switch]$SkipInfrastructure
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$secretsPath = Join-Path $PSScriptRoot '.secrets.txt'

function Write-Step {
    param([string]$Text)
    Write-Host ''
    Write-Host "==> $Text" -ForegroundColor Cyan
}

# The Azure CLI is a native program, so a failure arrives as an exit code and
# not as a PowerShell error: $ErrorActionPreference does nothing for it and
# try/catch never fires. Every call goes through one of these two helpers so
# that a failed step stops the script instead of letting the next step run
# against a resource that was never created.

function Invoke-Az {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments)

    & az @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "az $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Test-Az {
    # For "does this exist" checks, where a non-zero exit is the answer and
    # not a problem. Output and errors are swallowed on purpose.
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $null = & az @Arguments --output none 2>&1
        return ($LASTEXITCODE -eq 0)
    }
    finally {
        $ErrorActionPreference = $previous
        $global:LASTEXITCODE = 0
    }
}

function New-StrongPassword {
    # Azure SQL requires three of: upper, lower, digit, symbol. Building the
    # password from one of each plus random filler guarantees that instead of
    # hoping for it. Look-alike characters (O/0, l/1) are left out because
    # this password gets read off the screen and typed by hand.
    #
    # The symbols exclude backslash, quotes and the dollar sign: the file this
    # is written to is read back with ConvertFrom-StringData, which treats a
    # backslash as an escape, and the value also travels through a PowerShell
    # command line.
    $upper = 'ABCDEFGHJKLMNPQRSTUVWXYZ'
    $lower = 'abcdefghijkmnopqrstuvwxyz'
    $digit = '23456789'
    $symbol = '!@#%^*-_=+'
    $all = $upper + $lower + $digit + $symbol

    $chars = @(
        $upper[(Get-Random -Maximum $upper.Length)]
        $lower[(Get-Random -Maximum $lower.Length)]
        $digit[(Get-Random -Maximum $digit.Length)]
        $symbol[(Get-Random -Maximum $symbol.Length)]
    )

    1..20 | ForEach-Object { $chars += $all[(Get-Random -Maximum $all.Length)] }

    return -join ($chars | Sort-Object { Get-Random })
}

# --- Prerequisites -----------------------------------------------------

Write-Step 'Checking the tools'

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'The Azure CLI is not installed. Install it with: winget install Microsoft.AzureCLI'
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK is not installed.'
}

if (-not (Test-Az account show)) {
    throw 'Not signed in to Azure. Run: az login'
}

$account = & az account show --output json | ConvertFrom-Json
Write-Host "Subscription: $($account.name)"
Write-Host "Signed in as: $($account.user.name)"

# --- Passwords ---------------------------------------------------------
#
# Kept across runs, because the database already has the old one.

if (Test-Path $secretsPath) {
    Write-Step 'Reusing the passwords from deploy/.secrets.txt'
    $secrets = Get-Content $secretsPath | ConvertFrom-StringData
    $sqlPassword = $secrets.SqlAdminPassword
    $demoPassword = $secrets.DemoPassword
}
else {
    Write-Step 'Generating the passwords'
    $sqlPassword = New-StrongPassword
    $demoPassword = New-StrongPassword

    @(
        '# FunSend deployment secrets. Not in git. Keep this file:'
        '# the SQL password cannot be read back out of Azure.'
        "SqlAdminPassword=$sqlPassword"
        "DemoPassword=$demoPassword"
    ) | Set-Content -Path $secretsPath -Encoding utf8

    Write-Host "Written to $secretsPath"
}

# --- Infrastructure ----------------------------------------------------

if (-not $SkipInfrastructure) {

    Write-Step "Resource group $ResourceGroup"
    Invoke-Az group create --name $ResourceGroup --location $Location --output none

    Write-Step "SQL server $SqlServerName"
    if (Test-Az sql server show --name $SqlServerName --resource-group $ResourceGroup) {
        Write-Host 'Already there.'
    }
    else {
        Invoke-Az sql server create `
            --name $SqlServerName `
            --resource-group $ResourceGroup `
            --location $Location `
            --admin-user $SqlAdminUser `
            --admin-password $sqlPassword `
            --output none
    }

    # 0.0.0.0-0.0.0.0 is Azure's own marker for "other Azure services", not a
    # range: it opens the server to App Service without opening it to the
    # internet.
    Write-Step 'Firewall rule for Azure services'
    Invoke-Az sql server firewall-rule create `
        --resource-group $ResourceGroup `
        --server $SqlServerName `
        --name AllowAzureServices `
        --start-ip-address 0.0.0.0 `
        --end-ip-address 0.0.0.0 `
        --output none

    Write-Step "Database $DatabaseName"
    if (Test-Az sql db show --name $DatabaseName --server $SqlServerName --resource-group $ResourceGroup) {
        Write-Host 'Already there.'
    }
    else {
        # The free offer first. It is a serverless General Purpose database
        # with a monthly allowance; AutoPause stops it rather than billing
        # when the allowance runs out, which is what a student account wants.
        $freeOk = Test-Az sql db create `
            --name $DatabaseName `
            --server $SqlServerName `
            --resource-group $ResourceGroup `
            --edition GeneralPurpose `
            --family Gen5 `
            --capacity 2 `
            --compute-model Serverless `
            --use-free-limit `
            --free-limit-exhaustion-behavior AutoPause

        if ($freeOk) {
            Write-Host 'Created on the free offer.'
        }
        else {
            Write-Warning 'The free database offer was refused (one per subscription, and not in every region).'
            Write-Warning 'Falling back to Basic, which is charged against the student credit.'

            Invoke-Az sql db create `
                --name $DatabaseName `
                --server $SqlServerName `
                --resource-group $ResourceGroup `
                --edition Basic `
                --output none
        }
    }

    Write-Step "App Service plan $AppName-plan (F1, free)"
    if (Test-Az appservice plan show --name "$AppName-plan" --resource-group $ResourceGroup) {
        Write-Host 'Already there.'
    }
    else {
        Invoke-Az appservice plan create `
            --name "$AppName-plan" `
            --resource-group $ResourceGroup `
            --location $Location `
            --is-linux `
            --sku F1 `
            --output none
    }

    Write-Step "Web app $AppName"
    if (Test-Az webapp show --name $AppName --resource-group $ResourceGroup) {
        Write-Host 'Already there.'
    }
    else {
        Invoke-Az webapp create `
            --name $AppName `
            --resource-group $ResourceGroup `
            --plan "$AppName-plan" `
            --runtime 'DOTNETCORE:8.0' `
            --output none
    }

    Write-Step 'Application settings'

    # /home is the one path App Service keeps across deployments and
    # restarts; everything under the site folder is replaced on each deploy,
    # so an upload written there would disappear with the next deployment.
    #
    # ForwardedHeaders is switched on because App Service terminates TLS at
    # its own front end: without it the application sees plain http from the
    # front end and the HTTPS redirect loops.
    Invoke-Az webapp config appsettings set `
        --name $AppName `
        --resource-group $ResourceGroup `
        --settings `
            ASPNETCORE_ENVIRONMENT=Production `
            ForwardedHeaders__Enabled=true `
            VideoStorage__RootPath=/home/data/videos `
            AvatarStorage__RootPath=/home/data/avatars `
            Seed__CreateDemoAccounts=true `
            "Seed__DemoPassword=$demoPassword" `
        --output none

    $connectionString = "Server=tcp:$SqlServerName.database.windows.net,1433;Initial Catalog=$DatabaseName;Persist Security Info=False;User ID=$SqlAdminUser;Password=$sqlPassword;MultipleActiveResultSets=True;Encrypt=True;TrustServerCertificate=False;Connection Timeout=60;"

    Invoke-Az webapp config connection-string set `
        --name $AppName `
        --resource-group $ResourceGroup `
        --connection-string-type SQLAzure `
        --settings DefaultConnection="$connectionString" `
        --output none

    Write-Step 'Forcing HTTPS'
    Invoke-Az webapp update `
        --name $AppName `
        --resource-group $ResourceGroup `
        --https-only true `
        --output none
}

# --- Deployment --------------------------------------------------------

Write-Step 'Publishing the application'

$publishDir = Join-Path ([System.IO.Path]::GetTempPath()) "funsend-publish-$(Get-Random)"
$zipPath = "$publishDir.zip"

& dotnet publish (Join-Path $repoRoot 'src/FunSend.Web/FunSend.Web.csproj') `
    --configuration Release `
    --output $publishDir `
    --nologo

if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

Write-Step 'Packing'
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -Force

Write-Step 'Uploading to App Service'
Invoke-Az webapp deploy `
    --name $AppName `
    --resource-group $ResourceGroup `
    --src-path $zipPath `
    --type zip `
    --output none

Remove-Item $publishDir -Recurse -Force
Remove-Item $zipPath -Force

# --- Check ---------------------------------------------------------------

$url = "https://$AppName.azurewebsites.net"

Write-Step 'Waiting for the application to answer'

# The first start applies the migrations and writes the seed data against a
# database that may still be resuming, so this waits rather than declaring
# failure on the first refused request.
$healthy = $false
foreach ($attempt in 1..30) {
    try {
        $response = Invoke-WebRequest -Uri "$url/health" -TimeoutSec 20 -UseBasicParsing
        if ($response.StatusCode -eq 200) {
            $healthy = $true
            break
        }
    }
    catch {
        Start-Sleep -Seconds 10
    }
}

Write-Host ''
if ($healthy) {
    Write-Host 'Deployed and healthy.' -ForegroundColor Green
}
else {
    Write-Warning 'The site did not report healthy within five minutes.'
    Write-Warning "Read the log with: az webapp log tail --name $AppName --resource-group $ResourceGroup"
}

Write-Host ''
Write-Host "Address:  $url"
Write-Host "Health:   $url/health"
Write-Host 'Accounts: admin@funsend.local, creator@funsend.local, viewer@funsend.local'
Write-Host "Password: in $secretsPath"
Write-Host ''
