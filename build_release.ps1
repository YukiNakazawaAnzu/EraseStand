# EraseStand 配布物の作成（ポータブル zip）
# 使い方：PowerShell で  .\build_release.ps1
# 出力：dist\EraseStand-<版>-win-x64.zip と SHA256SUMS.txt
# 配布物に settings.json・logs・output・Probe・試験ログは入れない。

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'src\EraseStand\EraseStand.csproj'
[xml]$x = Get-Content $proj -Encoding UTF8
$ver = ($x.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$name = "EraseStand-$ver-win-x64"
$work = Join-Path $root "dist_build"
$stage = Join-Path $work $name
$dist = Join-Path $root 'dist'

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $stage, $dist | Out-Null

# 公開版（Release、開発用ガードなし）・ランタイム同梱の単一ファイル
dotnet publish $proj -c Release -p:Portable=true -o $stage
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

# 念のため、配布してはいけないものが混ざっていないか
foreach ($bad in 'settings.json', 'logs', 'output', '*.pdb', 'Probe*') {
    $hit = Get-ChildItem $stage -Filter $bad -Recurse -ErrorAction SilentlyContinue
    if ($hit) { throw "must not ship: $($hit.FullName -join ', ')" }
}

# テキストは UTF-8（BOM 付き）・CRLF
function Copy-Text($src, $dst) {
    $t = [IO.File]::ReadAllText($src, [Text.Encoding]::UTF8) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText($dst, $t, (New-Object Text.UTF8Encoding($true)))
}
Copy-Text (Join-Path $root 'docs\README_ja.txt') (Join-Path $stage 'README_ja.txt')
Copy-Text (Join-Path $root 'docs\README_en.txt') (Join-Path $stage 'README_en.txt')
Copy-Text (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')

# 他者のソフトウェアのライセンス（QRCoder、.NET ランタイム、WPF、System.Management）
$nuget = Join-Path $env:USERPROFILE '.nuget\packages'
$rt = Get-ChildItem (Join-Path $nuget 'microsoft.netcore.app.runtime.win-x64') | Sort-Object Name | Select-Object -Last 1
$wd = Get-ChildItem (Join-Path $nuget 'microsoft.windowsdesktop.app.runtime.win-x64') | Sort-Object Name | Select-Object -Last 1
$sb = New-Object Text.StringBuilder
[void]$sb.Append([IO.File]::ReadAllText((Join-Path $root 'docs\THIRD-PARTY-NOTICES_header.txt'), [Text.Encoding]::UTF8))
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine("2. .NET $($rt.Name) runtime (Microsoft.NETCore.App) - https://github.com/dotnet/runtime")
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine([IO.File]::ReadAllText((Join-Path $rt.FullName 'LICENSE.TXT')))
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine("3. Windows Desktop $($wd.Name) runtime (WPF) - https://github.com/dotnet/wpf")
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine([IO.File]::ReadAllText((Join-Path $wd.FullName 'LICENSE')))
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine("4. System.Management 10.0.0 - MIT License, Copyright (c) .NET Foundation and Contributors")
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine("Third-party notices of the .NET runtime (THIRD-PARTY-NOTICES.TXT)")
[void]$sb.AppendLine("==============================================================================")
[void]$sb.AppendLine([IO.File]::ReadAllText((Join-Path $rt.FullName 'THIRD-PARTY-NOTICES.TXT')))
$notice = $sb.ToString() -replace "`r?`n", "`r`n"
[IO.File]::WriteAllText((Join-Path $stage 'THIRD-PARTY-NOTICES.txt'), $notice, (New-Object Text.UTF8Encoding($true)))

# zip（ファイル名は半角英数字。Vector の条件）
$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

$exeHash = (Get-FileHash (Join-Path $stage 'EraseStand.exe') -Algorithm SHA256).Hash.ToLower()
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
$sums = "$zipHash  $name.zip`r`n$exeHash  $name/EraseStand.exe`r`n"
[IO.File]::WriteAllText((Join-Path $dist "$name.SHA256SUMS.txt"), $sums, (New-Object Text.UTF8Encoding($false)))

Write-Host "zip : $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
Write-Host "zip  sha256: $zipHash"
Write-Host "exe  sha256: $exeHash"
