<#
.SYNOPSIS
    Deletes everything azure-deploy.ps1 created.

.DESCRIPTION
    Removes the whole resource group, which is why the deploy script puts
    every resource in one. Run this after the defence: an Azure SQL database
    keeps consuming the student credit while it exists, whether or not anyone
    visits the site.

    This cannot be undone. The database and the uploaded videos go with it.

.EXAMPLE
    ./deploy/azure-teardown.ps1 -ResourceGroup funsend-rg
#>

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string]$ResourceGroup = 'funsend-rg'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'The Azure CLI is not installed.'
}

Write-Host "Resources in $ResourceGroup :" -ForegroundColor Cyan
& az resource list --resource-group $ResourceGroup --output table
if ($LASTEXITCODE -ne 0) {
    throw "Could not read the resource group $ResourceGroup."
}

if ($PSCmdlet.ShouldProcess($ResourceGroup, 'Delete the resource group and everything in it')) {
    & az group delete --name $ResourceGroup --yes --no-wait
    if ($LASTEXITCODE -ne 0) {
        throw 'Deleting the resource group failed.'
    }

    Write-Host ''
    Write-Host 'Deletion started. It runs in the background and takes a few minutes.'
    Write-Host "Check with: az group show --name $ResourceGroup"
}
