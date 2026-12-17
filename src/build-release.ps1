[CmdletBinding()]
param(
    [ValidateSet('FrameworkDependent', 'Standalone', 'All')]
    [string]$Mode = 'All',

    [switch]$RunTests
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$appProj = Join-Path $root 'DiskCat.App\DiskCat.App.csproj'
$testsProj = Join-Path $root 'DiskCat.Tests\DiskCat.Tests.csproj'
$publishDir = Join-Path $root 'publish'
$standaloneDir = Join-Path $root 'publish-standalone'

function Invoke-DotNet {
    param([string[]]$Arguments)
    Write-Host "`n>>> dotnet $($Arguments -join ' ')" -ForegroundColor Cyan
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet 命令执行失败（退出码 $LASTEXITCODE）"
    }
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1MB) { return ('{0:F2} MB' -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ('{0:F1} KB' -f ($Bytes / 1KB)) }
    return "$Bytes B"
}

if ($RunTests) {
    Write-Host '=== 运行端到端自动化测试 (DiskCat.Tests) ===' -ForegroundColor Yellow
    Invoke-DotNet @('run', '--project', $testsProj, '-c', 'Release')
}

if ($Mode -eq 'FrameworkDependent' -or $Mode -eq 'All') {
    Write-Host "`n=== 发布轻量依赖版 -> $publishDir ===" -ForegroundColor Green
    if (Test-Path $publishDir) {
        Get-ChildItem -Path $publishDir -File | Remove-Item -Force
    }
    Invoke-DotNet @(
        'publish', $appProj,
        '-c', 'Release',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $publishDir
    )
}

if ($Mode -eq 'Standalone' -or $Mode -eq 'All') {
    Write-Host "`n=== 发布零依赖单文件绿色版 (win-x64) -> $standaloneDir ===" -ForegroundColor Green
    if (Test-Path $standaloneDir) {
        Get-ChildItem -Path $standaloneDir -File | Remove-Item -Force
    }
    # 注：DiskCat.App.csproj 已在 PublishSingleFile=true 时自动启用 IncludeAllContentForSelfExtract=true，
    # 以兼容 .NET 11 WPF 混合模式程序集 DirectWriteForwarder.dll 的单文件解包加载。
    Invoke-DotNet @(
        'publish', $appProj,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:IncludeAllContentForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $standaloneDir
    )

    [xml]$project = Get-Content -LiteralPath $appProj -Raw -Encoding UTF8
    $versionNode = $project.SelectSingleNode('/Project/PropertyGroup/Version[normalize-space()]')
    $version = if ($versionNode) { $versionNode.InnerText.Trim() } else { '0.0.0' }
    if ($version.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
        throw "项目版本号包含无效的文件名字符：$version"
    }

    $exePath = Join-Path $standaloneDir 'DiskCat.exe'
    $zipPath = Join-Path $standaloneDir "DiskCat-v${version}-win-x64.zip"
    Compress-Archive -LiteralPath $exePath -DestinationPath $zipPath
}

Write-Host "`n================ 发布产物汇总 ================" -ForegroundColor Cyan
if ($Mode -eq 'FrameworkDependent' -or $Mode -eq 'All') {
    $files = Get-ChildItem -Path $publishDir -File
    $total = ($files | Measure-Object -Property Length -Sum).Sum
    Write-Host ("轻量依赖版 (publish\): 共 {0} 个文件，总计 {1}" -f $files.Count, (Format-Size $total))
    $files | ForEach-Object { Write-Host ("  - {0,-28} {1}" -f $_.Name, (Format-Size $_.Length)) }
}
if ($Mode -eq 'Standalone' -or $Mode -eq 'All') {
    $files = Get-Item -LiteralPath $exePath, $zipPath
    $total = ($files | Measure-Object -Property Length -Sum).Sum
    Write-Host ("跨机单文件版 (publish-standalone\): 共 {0} 个文件，总计 {1}" -f $files.Count, (Format-Size $total))
    foreach ($file in $files) {
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("  - {0,-28} {1}（{2} 字节）" -f $file.Name, (Format-Size $file.Length), $file.Length)
        Write-Host "    SHA-256: $hash"
    }
}
Write-Host "==============================================" -ForegroundColor Cyan
