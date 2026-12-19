# Build GitHubSmooth.exe (GitHub 畅行助手) with the .NET Framework compiler that ships with Windows.
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root "src"
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }

$sources = Get-ChildItem -Path $src -Filter *.cs | ForEach-Object { $_.FullName }

$args = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:anycpu",
    "/debug-",
    "/out:$dist\GitHubSmooth.exe",
    "/win32icon:$root\assets\app.ico",
    "/win32manifest:$root\app.manifest",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Net.Http.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.IO.Compression.dll",
    "/r:System.IO.Compression.FileSystem.dll"
) + $sources

& $csc @args
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }

$exe = Join-Path $dist "GitHubSmooth.exe"
$info = Get-Item $exe
Write-Host ("Built {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)
