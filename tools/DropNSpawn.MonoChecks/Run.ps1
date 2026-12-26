param(
    [string] $GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim',
    [string] $GameManaged = '',
    [string] $ModDll = "$PSScriptRoot\..\..\bin\Debug\DropNSpawn.dll",
    [string] $EwdDll = "$PSScriptRoot\..\..\Libs\ExpandWorldData.dll",
    [string] $StartupAcceleratorDll = '',
    [string] $EpicLootDll = '',
    [string] $EspDll = '',
    [string] $PovDll = '',
    [switch] $EwdHandoffFailure,
    [switch] $WithoutEwd,
    [switch] $KeepArtifacts
)
$ErrorActionPreference = 'Stop'

# The probe requires private copies of its dependencies. Only touch this run's
# freshly created workspace. Traverse one level at a time to reject junctions.
function Clear-MonoProbeWorkspace {
    param([string] $TempRoot, [string] $RunName, [string] $Workspace, [string] $Failure)

    $root = Get-Item -LiteralPath $Workspace -Force
    if (!$root.PSIsContainer -or $root.Parent.FullName.TrimEnd('\') -ne $TempRoot.TrimEnd('\') -or $root.Name -ne $RunName -or
        ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected workspace $Workspace"
    }

    $folders = [Collections.Generic.List[IO.DirectoryInfo]]::new()
    $files = [Collections.Generic.List[IO.FileInfo]]::new()
    $folders.Add($root)
    for ($i = 0; $i -lt $folders.Count; $i++) {
        foreach ($item in Get-ChildItem -LiteralPath $folders[$i].FullName -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Unexpected link $($item.FullName)"
            }
            if ($item.PSIsContainer) { $folders.Add($item) } else { $files.Add($item) }
        }
    }

    if ($Failure) {
        New-Item -ItemType File -Path (Join-Path $Workspace 'failure.txt') -Value $Failure | Out-Null
        Write-Host "Mono test diagnostics retained in $Workspace"
    }
    foreach ($file in $files) {
        if ($file.DirectoryName -eq $Workspace) {
            if ($file.Name -eq '.mono-running') { continue }
            if ($Failure -and $file.Name -in 'stdout.txt','stderr.txt') {
                if ($file.Length -le 1MB) { continue }
                # Keep the last MiB, where Mono normally reports the exception and stack.
                $tail = Join-Path $Workspace ($file.BaseName + '.tail.txt')
                $inputLog = $file.OpenRead()
                try {
                    $null = $inputLog.Seek(-1MB, [IO.SeekOrigin]::End)
                    $tailLog = [IO.File]::Open($tail, 'CreateNew', 'Write', 'None')
                    try { $inputLog.CopyTo($tailLog) } finally { $tailLog.Dispose() }
                } finally { $inputLog.Dispose() }
            }
        }
        Remove-Item -LiteralPath $file.FullName -Force
    }
    for ($i = $folders.Count - 1; $i -gt 0; $i--) {
        [IO.Directory]::Delete($folders[$i].FullName, $false)
    }
}

if ($EwdHandoffFailure -and (!$StartupAcceleratorDll -or $WithoutEwd)) { throw 'Handoff failure checks require EWD and StartupAccelerator.' }
$managed = if ($GameManaged) { $GameManaged } else { Join-Path $GamePath 'valheim_Data\Managed' }
$core = Join-Path $GamePath 'BepInEx\core'
$runtime = Join-Path $GamePath 'MonoBleedingEdge\EmbedRuntime'
$config = Join-Path $GamePath 'MonoBleedingEdge\etc'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$sdk = @(& dotnet --list-sdks | Select-Object -Last 1)[0]
if ($sdk -notmatch '^([^ ]+) \[(.+)\]$') { throw 'A .NET SDK is required.' }
$compiler = Join-Path (Join-Path $Matches[2] $Matches[1]) 'Roslyn\bincore\csc.dll'
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath()) -Force).FullName
$runName = 'DropNSpawn-Mono-' + [Guid]::NewGuid().ToString('N')
$directory = Join-Path $tempRoot $runName
$marker = Join-Path $directory '.mono-running'
$process = $null
$runLock = $null
$failure = 'Mono test interrupted.'
$compilerOutput = @()
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    $runLock = [IO.File]::Open($marker, 'CreateNew', 'Write', 'Read')
    if ($KeepArtifacts) {
        New-Item -ItemType File -Path (Join-Path $directory '.keep-artifacts') | Out-Null
    }
    $hostExe = Join-Path $directory 'CompatibilityMonoHost.exe'
    $probe = Join-Path $directory 'CompatibilityProbe.dll'
    $references = @('mscorlib.dll','System.dll','System.Core.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
    & dotnet $compiler /nologo /noconfig /nostdlib+ /langversion:latest @references /target:exe /platform:x64 "/out:$hostExe" "$PSScriptRoot/CompatibilityMonoHost.cs" | Tee-Object -Variable compilerOutput
    if ($LASTEXITCODE) { throw 'Mono host compilation failed.' }
    $gameReferences = @('assembly_valheim.dll','assembly_utils.dll','assembly_guiutils.dll','UnityEngine.CoreModule.dll','UnityEngine.PhysicsModule.dll','netstandard.dll') | ForEach-Object { '/reference:' + (Join-Path $managed $_) }
    $libraryReferences = @('0Harmony.dll','BepInEx.dll') | ForEach-Object { '/reference:' + (Join-Path $core $_) }
    & dotnet $compiler /nologo /noconfig /nostdlib+ /langversion:latest @references @gameReferences @libraryReferences /target:library "/out:$probe" "$PSScriptRoot/CompatibilityProbe.cs" "$PSScriptRoot/HeadlessZdoFixture.cs" "$PSScriptRoot/LootPriorityProbe.cs" "$PSScriptRoot/ObjectStackProbe.cs" "$PSScriptRoot/ObjectSnapshotProbe.cs" "$PSScriptRoot/SpawnIntervalProbe.cs" "$PSScriptRoot/SpawnLimitProbe.cs" | Tee-Object -Variable compilerOutput
    if ($LASTEXITCODE) { throw 'Mono probe compilation failed.' }
    $isolatedMod = Join-Path $directory 'DropNSpawn.dll'
    Copy-Item -LiteralPath $ModDll -Destination $isolatedMod
    # Only this disposable test folder receives dependencies, never the game folder.
    Get-ChildItem -LiteralPath $core -Filter *.dll | Copy-Item -Destination $directory
    if (!$WithoutEwd) { Copy-Item -LiteralPath $EwdDll -Destination (Join-Path $directory 'ExpandWorldData.dll') }
    if ($StartupAcceleratorDll) { Copy-Item -LiteralPath $StartupAcceleratorDll -Destination (Join-Path $directory 'StartupAccelerator.dll') }
    if ($EpicLootDll) { Copy-Item -LiteralPath $EpicLootDll -Destination (Join-Path $directory 'EpicLoot.dll') }
    if ($EspDll) { Copy-Item -LiteralPath $EspDll -Destination (Join-Path $directory 'ESP.dll') }
    if ($PovDll) { Copy-Item -LiteralPath $PovDll -Destination (Join-Path $directory 'PathOfValheiman.dll') }
    if ($EwdHandoffFailure) { New-Item -ItemType File -Path (Join-Path $directory 'ewd-handoff-failure') | Out-Null }
    # EWD 1.73 has an external YAML dependency; this remains a test-folder copy only.
    Copy-Item -LiteralPath "$PSScriptRoot\..\..\bin\Debug\YamlDotNet.dll" -Destination $directory
    $stdout = Join-Path $directory 'stdout.txt'
    $stderr = Join-Path $directory 'stderr.txt'
    $arguments = @($runtime,$managed,$config,$probe,$isolatedMod) | ForEach-Object { '"' + $_ + '"' }
    $process = Start-Process -FilePath $hostExe -ArgumentList $arguments -WorkingDirectory $directory -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $null = $process.Handle
    if (!$process.WaitForExit(30000)) { throw 'Mono probe timed out.' }
    $process.WaitForExit() # Drain redirected output before reading the logs.
    Get-Content -LiteralPath $stdout,$stderr
    if ($process.ExitCode -ne 0) { throw "Mono probe failed with exit code $($process.ExitCode)." }
    $failure = $null
}
catch {
    $failure = (@($_.Exception.Message, $_.ScriptStackTrace) + @($compilerOutput)) -join [Environment]::NewLine
    if ($failure.Length -gt 65536) { $failure = $failure.Substring(0, 65536) }
    throw
}
finally {
    try {
        if ($process -and !$process.HasExited) {
            $process.Kill()
            if (!$process.WaitForExit(5000)) { throw 'The Mono host is still running.' }
        }
        if ($runLock) {
            if ($KeepArtifacts -or (Test-Path -LiteralPath (Join-Path $directory '.keep-artifacts'))) {
                Write-Host "Test artifacts retained: $directory"
                $KeepArtifacts = $true
            } else {
                Clear-MonoProbeWorkspace -TempRoot $tempRoot -RunName $runName -Workspace $directory -Failure $failure
            }
            $runLock.Dispose()
            Remove-Item -LiteralPath $marker -Force
            if (!$KeepArtifacts -and !$failure) { [IO.Directory]::Delete($directory, $false) }
        }
    } catch {
        # Preserve the original probe error and never fall back to a recursive delete.
        Write-Warning "Could not finish cleanup of $directory. $($_.Exception.Message)"
    } finally {
        if ($runLock) { $runLock.Dispose() }
        if ($process) { $process.Dispose() }
    }
}
