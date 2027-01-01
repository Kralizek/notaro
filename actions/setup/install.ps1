# Downloads one exact Notaro release for Windows, checks it and installs the executable. Used by the setup Action, and by
# hand. VERSION is required. SHA256, INSTALL_DIRECTORY and DOWNLOAD_URL (the folder with the assets) are optional environment
# variables. Only without INSTALL_DIRECTORY, the folder is added to the PATH of the user. Works with Windows PowerShell 5.1.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'  # Otherwise Windows PowerShell downloads many times slower.
    function Fail($reason) { throw "Notaro was not installed: $reason" }

    $version = $env:VERSION
    if ($version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { Fail "'$version' is not an exact version such as 0.1.0." }
    $url = if ($env:DOWNLOAD_URL) { $env:DOWNLOAD_URL } else { "https://github.com/Kralizek/notaro/releases/download/v$version" }

    if ($env:OS -ne 'Windows_NT') { Fail 'this installer is for Windows.' }
    $directory = if ($env:INSTALL_DIRECTORY) { $env:INSTALL_DIRECTORY } else { Join-Path $env:LOCALAPPDATA 'Programs\notaro' }
    $architecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($architecture -ne 'AMD64') { Fail "the architecture $architecture is not supported." }

    $archive = "notaro-$version-win-x64.tar.gz"
    $temporary = Join-Path ([IO.Path]::GetTempPath()) ('notaro-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $temporary | Out-Null
    try {
        function Download($name) {
            $target = Join-Path $temporary $name
            try {
                if ($url -like 'file:*') {
                    Copy-Item -LiteralPath (Join-Path ([Uri]$url).LocalPath $name) $target
                }
                else {
                    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
                    Invoke-WebRequest -UseBasicParsing -Uri "$url/$name" -OutFile $target
                }
            }
            catch { Fail "$url/$name cannot be downloaded. $($_.Exception.Message)" }
            $target
        }

        $file = Download $archive
        $expected = $env:SHA256
        if (-not $expected) {
            $line = Get-Content (Download 'SHA256SUMS') | Where-Object { ($_ -split '\s+\*?', 2)[1] -ceq $archive } | Select-Object -First 1
            if (-not $line) { Fail "there is no checksum for $archive." }
            $expected = ($line -split '\s+', 2)[0]
        }
        # Windows PowerShell does not find Get-FileHash when it was started from PowerShell 7.
        $actual = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($file))) -replace '-'
        if ($actual -ne $expected) { Fail "the SHA-256 of $archive is $($actual.ToLowerInvariant()) instead of $expected." }

        # The one of Windows. A 'tar' of Git on the path would take 'C:' for the name of another machine.
        & (Join-Path $env:SystemRoot 'System32\tar.exe') -xzf $file -C $temporary notaro.exe
        if ($LASTEXITCODE -ne 0) { Fail "$archive cannot be unpacked." }
        & (Join-Path $temporary 'notaro.exe') --version | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail 'the executable does not start.' }
        New-Item -ItemType Directory -Force $directory | Out-Null
        Copy-Item -Force -LiteralPath (Join-Path $temporary 'notaro.exe') $directory
    }
    finally { Remove-Item -Recurse -Force -LiteralPath $temporary }
    Write-Output "Installed Notaro $version in $directory."

    if (-not $env:INSTALL_DIRECTORY) {
        # Not read through [Environment], which would replace variables such as %USERPROFILE% in the other entries.
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
        $path = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if (($path -split ';') -notcontains $directory) {
            $entries = @($path -split ';' | Where-Object { $_ }) + $directory
            $key.SetValue('Path', ($entries -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)
            # Removing a variable that does not exist still tells running programs that the environment has changed.
            [Environment]::SetEnvironmentVariable('NOTARO_INSTALLER', $null, 'User')
            Write-Output 'The folder was added to your PATH. Open a new terminal to use it.'
        }
        $key.Dispose()
    }
}
