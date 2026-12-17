$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Missing .NET Framework C# compiler.' }
Push-Location $PSScriptRoot
try {
    $artifactName = 'EInkFrameManager.exe'
    & $compiler /nologo /unsafe /target:winexe "/out:$artifactName" /win32icon:assets\bear-bw.ico /win32manifest:app.manifest /resource:assets\bear-bw.png,bear_bw.png /resource:assets\bear-color.png,bear_color.png /resource:assets\bear-bw.ico,bear_bw.ico /resource:assets\bear-color.ico,bear_color.ico /resource:assets\cat-master.png,cat_master.png /resource:assets\master-background.png,master_background.png /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Web.Extensions.dll src\Program.cs src\AppUpdate.cs src\MainForm.cs src\FrameClient.cs src\FrameEncoder.cs src\GalleryStore.cs src\WifiProvisioner.cs
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    $workspaceRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
    $destinationName = (-join ([char[]]@(0x5c0f,0x718a,0x753b,0x96c6))) + '.exe'
    try {
        Copy-Item -LiteralPath $artifactName -Destination (Join-Path $workspaceRoot $destinationName) -Force
        Write-Host 'Built the manager and copied the new app to the workspace root.'
    }
    catch [System.IO.IOException] {
        $fallbackName = $destinationName.Replace('.exe', '-clear.exe')
        Copy-Item -LiteralPath $artifactName -Destination (Join-Path $workspaceRoot $fallbackName) -Force
        Write-Host 'The original app is running. New build copied to the workspace root as a clear version.'
    }
}
finally { Pop-Location }


