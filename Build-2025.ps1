param(
    [string]$SWDir = "$env:ProgramW6432\SOLIDWORKS Corp\SOLIDWORKS",
    [string]$MSBuild = "\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
)
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $SWDir = (Resolve-Path $SWDir).Path
    $MSBuild = (Resolve-Path $MSBuild).Path
    $compiler = Join-Path (Split-Path $MSBuild) "Roslyn\csc.exe"
    $installed = Join-Path $SWDir "URDFExporter"
    $page = Get-Content -Raw SW2URDF\URDFExport\ExportPropertyManager.cs
    $controls = [regex]::Matches($page, 'AddControl2\(\s*(\w+),') | ForEach-Object { $_.Groups[1].Value }
    $ids = foreach ($ctrl in $controls) {
        $match = [regex]::Match($page, "const int $ctrl = (\d+)")
        if (!$match.Success) { throw "Missing ID for $ctrl" }
        $match.Groups[1].Value
    }
    if ($controls.Count -lt 20 -or ($ids | Sort-Object -Unique).Count -ne $controls.Count) { throw "Duplicate or missing control IDs" }
    Write-Output "PASS $($controls.Count) distinct PropertyManager controls"
    & $MSBuild SW2URDF\SW2025.csproj /nologo /v:minimal /t:Rebuild "/p:SWDir=$SWDir" "/p:FrameworkPathOverride=$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    if ($LASTEXITCODE) { throw "Exporter build failed" }
    & $compiler /nologo /target:winexe /platform:x64 /out:build\SW2URDF.Status.exe Diagnostics\Status.cs
    if ($LASTEXITCODE) { throw "Status build failed" }
    & $compiler /nologo /platform:x64 /reference:build\SW2URDF.dll /reference:System.Xml.Linq.dll /out:build\Checks.exe Diagnostics\Tests.cs Diagnostics\ExportChecks.cs
    if ($LASTEXITCODE) { throw "Test build failed" }
    & .\build\Checks.exe
    if ($LASTEXITCODE) { throw "Tests failed" }
    & $compiler /nologo /target:winexe /platform:x64 /out:build\SW2URDF-2025-R3.exe /win32manifest:Diagnostics\Patch.manifest /resource:build\SW2URDF.dll,SW2URDF.dll /resource:build\SW2URDF.pdb,SW2URDF.pdb /resource:build\SW2URDF.Status.exe,SW2URDF.Status.exe Diagnostics\Patch.cs
    if ($LASTEXITCODE) { throw "Patch build failed" }

    # Exercise the actual package code in a fresh sandbox. Never patch the installation during build.
    $test = New-Item -ItemType Directory -Path ("build\install-test-" + [guid]::NewGuid())
    $dll = "SW2URDF.dll"
    $pdb = "SW2URDF.pdb"
    $monitor = "SW2URDF.Status.exe"
    $patch = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path 'build\SW2URDF-2025-R3.exe').Path))
    $apply = $patch.GetType('Patch').GetMethod('Apply',[Reflection.BindingFlags]'Static,NonPublic')
    $files = @($dll,$pdb,$monitor)
    foreach ($file in $files) {
        $path = Join-Path $installed $file
        if (Test-Path -LiteralPath "$path.working-R2") { $path = "$path.working-R2" }
        Copy-Item -LiteralPath $path -Destination (Join-Path $test.FullName $file)
    }
    $apply.Invoke($null,@($test.FullName,$false))
    foreach ($file in $files) {
        if ((Get-FileHash "$test\$file").Hash -ne (Get-FileHash "build\$file").Hash) { throw "Upgrade mismatch for $file" }
    }
    $apply.Invoke($null,@($test.FullName,$true))
    foreach ($file in $files) {
        if ((Get-FileHash "$test\$file").Hash -ne (Get-FileHash "$test\$file.working-R2").Hash) { throw "Restore mismatch for $file" }
    }
    Set-Content -LiteralPath "$test\$dll" -Value "unexpected"
    $rejected = $false
    try { $apply.Invoke($null,@($test.FullName,$false)) }
    catch { $rejected = $_.Exception.GetBaseException().Message -like 'Unexpected file*' }
    if (!$rejected) { throw "Unsupported version accepted" }
    foreach ($file in $files) {
        Remove-Item -LiteralPath (Join-Path $test.FullName "$file.working-R2")
        Remove-Item -LiteralPath (Join-Path $test.FullName $file)
    }
    [IO.Directory]::Delete($test.FullName)
    Write-Output "PASS sandbox R2 upgrade, byte-for-byte R2 restore, incompatible build refused"
    Get-FileHash build\SW2URDF-2025-R3.exe
} finally { Pop-Location }
