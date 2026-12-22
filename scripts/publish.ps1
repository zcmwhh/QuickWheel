[CmdletBinding()]
param(
    [string]$DotnetPath = $env:DOTNET,
    [string]$InnoSetupPath = $env:INNO_SETUP_ISCC,
    [string]$Runtime = 'win-x64',
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [switch]$NoZip
)

. (Join-Path $PSScriptRoot 'common.ps1')
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Resolve-QuickWheelDotnet -Requested $DotnetPath
Assert-QuickWheelSdk -DotnetPath $dotnet

$version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw -Encoding UTF8).Trim()
$publishDir = Join-Path $root 'artifacts\publish'
$distDir = Join-Path $root "dist\QuickWheel-$Runtime"
$distAssetsDir = Join-Path $root 'dist'
$zipPath = Join-Path $distAssetsDir "QuickWheel-v$version-$Runtime.zip"
$setupPath = Join-Path $distAssetsDir "QuickWheel-Setup-v$version.exe"
$sumsPath = Join-Path $distAssetsDir 'SHA256SUMS.txt'

function Resolve-QuickWheelInnoCompiler {
    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($InnoSetupPath)) { $candidates.Add($InnoSetupPath) }
    if (-not [string]::IsNullOrWhiteSpace($env:INNO_SETUP_ISCC)) { $candidates.Add($env:INNO_SETUP_ISCC) }
    foreach ($base in @($env:LOCALAPPDATA, $env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($base)) { continue }
        $candidates.Add((Join-Path $base 'Programs\Inno Setup 6\ISCC.exe'))
        $candidates.Add((Join-Path $base 'Inno Setup 6\ISCC.exe'))
    }
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) { $candidates.Add($command.Source) }
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    return $null
}

Push-Location $root
try {
    if (-not $SkipTests) {
        Write-Host '==> 运行核心单元测试' -ForegroundColor Cyan
        & $dotnet run --project 'tests\QuickWheel.Core.Tests\QuickWheel.Core.Tests.csproj' -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw '单元测试失败，已中止发布。' }
    }

    Reset-QuickWheelOutputDirectory -RepositoryRoot $root -Path $publishDir -ExpectedLeaf 'publish'
    Write-Host "==> 发布自包含免安装版本 ($Runtime)" -ForegroundColor Cyan
    & $dotnet publish 'src\QuickWheel\QuickWheel.csproj' -c Release -r $Runtime --self-contained true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $publishDir --nologo
    if ($LASTEXITCODE -ne 0) { throw '发布失败。' }

    $publishedExe = Join-Path $publishDir 'QuickWheel.exe'
    if (-not (Test-Path -LiteralPath $publishedExe)) { throw "发布输出中缺少 QuickWheel.exe：$publishDir" }

    Reset-QuickWheelOutputDirectory -RepositoryRoot $root -Path $distDir -ExpectedLeaf "QuickWheel-$Runtime"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    Copy-Item -Path (Join-Path $publishDir '*') -Destination $distDir -Recurse -Force
    Get-ChildItem -LiteralPath $distDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    Copy-Item -LiteralPath (Join-Path $root 'docs\使用说明.txt') -Destination (Join-Path $distDir '使用说明.txt') -Force

    if (-not $NoZip) {
        if (Test-Path -LiteralPath $zipPath) {
            $zipFull = [System.IO.Path]::GetFullPath($zipPath)
            $distFull = [System.IO.Path]::GetFullPath((Join-Path $root 'dist'))
            if (-not $zipFull.StartsWith($distFull + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "拒绝覆盖非 dist 目录下的压缩包：$zipFull"
            }
            Remove-Item -LiteralPath $zipFull -Force
        }
        Compress-Archive -Path (Join-Path $distDir '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force
    }

    if (-not $SkipInstaller) {
        $iscc = Resolve-QuickWheelInnoCompiler
        if ($null -eq $iscc) {
            throw '未找到 Inno Setup 6 的 ISCC.exe。请安装 Inno Setup，或用 -InnoSetupPath 指定路径；仅构建便携版可加 -SkipInstaller。'
        }
        Write-Host "==> 构建当前用户安装器（Inno Setup：$iscc）" -ForegroundColor Cyan
        & $iscc "/DAppVersion=$version" "/DSourceDir=$publishDir" "/DOutputDir=$distAssetsDir" (Join-Path $root 'installer\QuickWheel.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup 安装器构建失败。' }
        if (-not (Test-Path -LiteralPath $setupPath)) { throw "安装器输出缺失：$setupPath" }
    }

    if (-not $NoZip -or -not $SkipInstaller) {
        $assetFiles = @()
        if (Test-Path -LiteralPath $zipPath) { $assetFiles += $zipPath }
        if (Test-Path -LiteralPath $setupPath) { $assetFiles += $setupPath }
        $sumLines = foreach ($file in $assetFiles) {
            $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant()
            "$hash  $(Split-Path -Leaf $file)"
        }
        Set-Content -LiteralPath $sumsPath -Value $sumLines -Encoding ASCII
    }

    $exeInfo = Get-Item -LiteralPath (Join-Path $distDir 'QuickWheel.exe')
    Write-Host ''
    Write-Host ("发布成功：{0}（{1:0.0} MB）" -f $exeInfo.FullName, ($exeInfo.Length / 1MB)) -ForegroundColor Green
    if (-not $NoZip) {
        $zipInfo = Get-Item -LiteralPath $zipPath
        Write-Host ("压缩包：{0}（{1:0.0} MB）" -f $zipInfo.FullName, ($zipInfo.Length / 1MB)) -ForegroundColor Green
    }
    if (Test-Path -LiteralPath $setupPath) {
        $setupInfo = Get-Item -LiteralPath $setupPath
        Write-Host ("安装器：{0}（{1:0.0} MB）" -f $setupInfo.FullName, ($setupInfo.Length / 1MB)) -ForegroundColor Green
    }
    if (Test-Path -LiteralPath $sumsPath) {
        Write-Host ("校验文件：{0}" -f $sumsPath) -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
