#Requires -Version 5.1
<#
.SYNOPSIS
    Compila e executa o WimManager no Windows.

.DESCRIPTION
    Restaura pacotes, compila em Release e inicia o aplicativo.
    Requer .NET 8 SDK e execução como Administrador (DISM).

.PARAMETER BuildOnly
    Apenas compila; não inicia o aplicativo.

.PARAMETER Publish
    Publica executável em bin\Release\net8.0-windows\win-x64\publish\
#>
param(
    [switch]$BuildOnly,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = $PSScriptRoot
$ProjectFile = Join-Path $ProjectRoot 'WimManager.csproj'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-DotNetSdk {
    try {
        $version = dotnet --version 2>$null
        if (-not $version) { return $false }
        $major = [int]($version.Split('.')[0])
        if ($major -lt 8) {
            Write-Warning "SDK detectado: $version. Recomenda-se .NET 8 ou superior."
        }
        return $true
    }
    catch {
        return $false
    }
}

if (-not (Test-DotNetSdk)) {
    Write-Error @"
.NET SDK não encontrado.
Instale o .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0
"@
    exit 1
}

if (-not (Test-Administrator)) {
    Write-Warning @"
Este script não está rodando como Administrador.
O WimManager e o DISM exigem privilégios elevados.
Reabra o PowerShell como Administrador e execute novamente.
"@
}

Push-Location $ProjectRoot
try {
    Write-Host "Restaurando pacotes..." -ForegroundColor Cyan
    dotnet restore $ProjectFile
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ($Publish) {
        Write-Host "Publicando (win-x64)..." -ForegroundColor Cyan
        dotnet publish $ProjectFile -c Release -r win-x64 --self-contained false
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $publishDir = Join-Path $ProjectRoot 'bin\Release\net8.0-windows\win-x64\publish'
        Write-Host "Publicado em: $publishDir" -ForegroundColor Green
        if (-not $BuildOnly) {
            $exe = Join-Path $publishDir 'WimManager.exe'
            if (Test-Path $exe) {
                Write-Host "Iniciando $exe ..." -ForegroundColor Cyan
                Start-Process -FilePath $exe -Verb RunAs
            }
        }
        exit 0
    }

    Write-Host "Compilando (Release)..." -ForegroundColor Cyan
    dotnet build $ProjectFile -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $exePath = Join-Path $ProjectRoot 'bin\Release\net8.0-windows\WimManager.exe'
    Write-Host "Build concluído: $exePath" -ForegroundColor Green

    if ($BuildOnly) {
        Write-Host "Modo -BuildOnly: não iniciando o aplicativo." -ForegroundColor Yellow
        exit 0
    }

    if (-not (Test-Path $exePath)) {
        Write-Error "Executável não encontrado: $exePath"
        exit 1
    }

    Write-Host "Iniciando WimManager..." -ForegroundColor Cyan
    if (Test-Administrator) {
        Start-Process -FilePath $exePath
    }
    else {
        Start-Process -FilePath $exePath -Verb RunAs
    }
}
finally {
    Pop-Location
}
