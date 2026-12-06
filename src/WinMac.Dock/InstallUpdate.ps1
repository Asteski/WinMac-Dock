param([Parameter(Mandatory=$true)][string]$RequestPath)
$ErrorActionPreference = 'Stop'
$request = Get-Content -LiteralPath $RequestPath -Raw | ConvertFrom-Json
$parent = Get-Process -Id $request.ParentId -ErrorAction SilentlyContinue
$stopped = $false
function Test-Installer {
    if ((Get-FileHash -LiteralPath $request.Installer -Algorithm SHA256).Hash -ne $request.Sha256) { throw 'Installer checksum mismatch.' }
    if ($request.Kind -eq 'Msix') {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($request.Installer)
        try {
            $entry = $archive.GetEntry('AppxManifest.xml')
            if (!$entry -or !$archive.GetEntry('AppxSignature.p7x')) { throw 'Unsigned or invalid MSIX package.' }
            $reader = [IO.StreamReader]::new($entry.Open())
            try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $identity = $manifest.Package.Identity
            if ($identity.Name -ne 'Asteski.WinMacDock' -or $identity.Publisher -ne 'CN=WinMac Dock' -or
                $identity.ProcessorArchitecture -ne $request.Architecture -or
                [version]$identity.Version -ne [version]($request.ExpectedVersion + '.0')) { throw 'MSIX identity, version or architecture mismatch.' }
        } finally { $archive.Dispose() }
    } elseif ($request.Kind -in @('NsisUser','NsisMachine')) {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($request.Installer)
        if ($version.ProductVersion.Split('-')[0] -ne $request.ExpectedVersion -or
            $version.FileDescription -ne ('WinMac Dock Setup (' + $request.Architecture + ')')) { throw 'Installer version or architecture mismatch.' }
    } else { throw 'Automatic installation is unavailable in this build.' }
}
try {
    Test-Installer
    [IO.File]::WriteAllText($request.Ready, 'ready')
    for ($i = 0; $i -lt 300; $i++) {
        if (Test-Path -LiteralPath $request.Cancel) { exit 0 }
        if (!$parent -or $parent.HasExited) { $stopped = $true; break }
        Start-Sleep -Milliseconds 100
    }
    if (!$stopped) { throw 'Dock did not exit; update cancelled.' }
    # Verify again after waiting; never run a changed or partial download.
    Test-Installer
    switch ($request.Kind) {
        'Msix' {
            Add-AppxPackage -Path $request.Installer -ErrorAction Stop
        }
        'NsisUser' {
            $installer = Start-Process -FilePath $request.Installer -ArgumentList '/S' -PassThru -Wait -WindowStyle Hidden
            if ($installer.ExitCode -ne 0) { throw "Installer failed ($($installer.ExitCode))." }
        }
        'NsisMachine' {
            $installer = Start-Process -FilePath $request.Installer -ArgumentList '/S /Machine' -Verb RunAs -PassThru -Wait -WindowStyle Hidden
            if ($installer.ExitCode -ne 0) { throw "Installer failed ($($installer.ExitCode))." }
        }
        default { throw 'Automatic installation is unavailable in this build.' }
    }
    @{Success=$true;Message='Update installed.'} | ConvertTo-Json | Set-Content -LiteralPath $request.Result -Encoding UTF8
} catch {
    @{Success=$false;Message=$_.Exception.Message} | ConvertTo-Json | Set-Content -LiteralPath $request.Result -Encoding UTF8
} finally {
    if ($stopped) {
        if ($request.Kind -eq 'Msix') {
            Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('shell:AppsFolder\' + $request.PackageFamily + '!WinMacDock') -WindowStyle Hidden
        } else {
            Start-Process -FilePath (Join-Path $request.InstallDirectory 'WinMac.Dock.exe') -ArgumentList '--startup' -WindowStyle Hidden
        }
    }
}
