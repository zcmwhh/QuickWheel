$ErrorActionPreference = 'Stop'

function Resolve-QuickWheelDotnet {
    [CmdletBinding()]
    param([string]$Requested)

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($Requested)) { $candidates.Add($Requested) }
    if (-not [string]::IsNullOrWhiteSpace($env:QUICKWHEEL_DOTNET)) { $candidates.Add($env:QUICKWHEEL_DOTNET) }
    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) { $candidates.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe')) }
    $pathCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $pathCommand) { $candidates.Add($pathCommand.Source) }

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        if (Test-Path -LiteralPath $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
        $command = Get-Command $candidate -ErrorAction SilentlyContinue
        if ($null -ne $command) { return $command.Source }
    }

    throw '未找到 .NET SDK。请安装 .NET 8 SDK，或通过 -DotnetPath（也可用环境变量 QUICKWHEEL_DOTNET / DOTNET_ROOT）指定 dotnet.exe。'
}

function Assert-QuickWheelSdk {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$DotnetPath)

    $sdkLines = & $DotnetPath --list-sdks 2>$null
    if ($LASTEXITCODE -ne 0 -or $null -eq $sdkLines) {
        throw "无法查询 .NET SDK 版本：$DotnetPath"
    }
    $hasNet8 = @($sdkLines | Where-Object { $_ -match '^8\.' }).Count -gt 0
    if (-not $hasNet8) {
        throw '构建本项目需要 .NET 8 SDK（8.0.x）。请安装后重试；最终发布的可执行文件是自包含的，使用者无需安装 .NET。'
    }
}

function Reset-QuickWheelOutputDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepositoryRoot,
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$ExpectedLeaf
    )

    $rootFull = [System.IO.Path]::GetFullPath($RepositoryRoot).TrimEnd('\', '/')
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $prefix = $rootFull + [System.IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "拒绝清理仓库外的目录：$full"
    }
    if ([System.IO.Path]::GetFileName($full) -ne $ExpectedLeaf) {
        throw "拒绝清理名称不符的目录：$full"
    }
    if (Test-Path -LiteralPath $full) {
        $item = Get-Item -LiteralPath $full
        if (-not $item.PSIsContainer) { throw "目标不是目录：$full" }
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
