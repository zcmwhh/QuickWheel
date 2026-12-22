[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$DotnetPath = $env:DOTNET,
    [switch]$SkipTests
)

. (Join-Path $PSScriptRoot 'common.ps1')
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Resolve-QuickWheelDotnet -Requested $DotnetPath
Assert-QuickWheelSdk -DotnetPath $dotnet

Push-Location $root
try {
    Write-Host "==> 构建核心库 ($Configuration)" -ForegroundColor Cyan
    & $dotnet build 'src\QuickWheel.Core\QuickWheel.Core.csproj' -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw 'QuickWheel.Core 构建失败。' }

    Write-Host '==> 构建 WPF 应用' -ForegroundColor Cyan
    & $dotnet build 'src\QuickWheel\QuickWheel.csproj' -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw 'QuickWheel 构建失败。' }

    if (-not $SkipTests) {
        Write-Host '==> 运行核心单元测试' -ForegroundColor Cyan
        & $dotnet run --project 'tests\QuickWheel.Core.Tests\QuickWheel.Core.Tests.csproj' -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw '单元测试失败。' }
    }

    Write-Host ''
    Write-Host "构建成功：src\QuickWheel\bin\$Configuration\net8.0-windows\QuickWheel.exe" -ForegroundColor Green
    Write-Host '要得到无需本机 .NET 运行时的最终版本，请运行 scripts\publish.ps1。'
}
finally {
    Pop-Location
}
