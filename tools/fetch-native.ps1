# Puts the native files that are not NuGet packages into third_party\ : the llama.cpp server and the speech detector.
# Both are pinned and checked by hash. Does nothing when they are already there.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # the progress bar makes downloads in Windows PowerShell many times slower
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Join-Path (Split-Path $PSScriptRoot) 'third_party'

$silero = @{
    Url = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx'
    Sha256 = '9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6'
}
$llama = @{
    Url = 'https://github.com/ggml-org/llama.cpp/releases/download/b13368/llama-b13368-bin-win-vulkan-x64.zip'
    Sha256 = '77549767d85ad0fa04d8c5823394baad7b24ee032e2f444b065c65d51e125a07'
    # The zip holds many tools. The server needs only these; the ggml-cpu files are one per processor family.
    Files = @('llama-server.exe', 'llama-server-impl.dll', 'llama-common.dll', 'llama.dll', 'mtmd.dll', 'ggml.dll',
              'ggml-base.dll', 'ggml-vulkan.dll', 'libomp.dll', 'LICENSE-LLVM-OpenMP') +
             @('alderlake', 'cannonlake', 'cascadelake', 'cooperlake', 'haswell', 'icelake', 'ivybridge', 'piledriver',
               'sandybridge', 'sapphirerapids', 'skylakex', 'sse42', 'x64', 'zen4' | ForEach-Object { "ggml-cpu-$_.dll" })
    # Tells this version from another one that may be lying in the folder.
    ServerSha256 = '31923b72b5b436294df62dc2804ece4bbffc30228166bc0cad6b9e3f63b6703c'
}

function Test-Hash($file, $sha256) {
    (Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -eq $sha256
}

function Get-Checked($url, $sha256, $file) {
    for ($try = 1; ; $try++) {
        try {
            Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing
            break
        } catch {
            if ($try -eq 3) { throw }
            Write-Host "  Download failed ($($_.Exception.Message)), trying again..."
            Start-Sleep -Seconds (3 * $try)
        }
    }
    if (-not (Test-Hash $file $sha256)) { throw "$url does not have the expected SHA-256. Nothing was installed." }
}

$temp = Join-Path $root ('download-' + [guid]::NewGuid().ToString('N'))
try {
    $target = Join-Path $root 'assets\silero_vad.onnx'
    if (Test-Hash $target $silero.Sha256) { Write-Host 'silero_vad.onnx is already there.' }
    else {
        Write-Host 'Getting silero_vad.onnx...'
        New-Item -ItemType Directory -Force $temp, (Split-Path $target) | Out-Null
        Get-Checked $silero.Url $silero.Sha256 (Join-Path $temp 'silero_vad.onnx')
        Move-Item -Force (Join-Path $temp 'silero_vad.onnx') $target
    }

    $folder = Join-Path $root 'llama'
    $missing = @($llama.Files | Where-Object { -not (Test-Path (Join-Path $folder $_)) })
    if ($missing.Count -eq 0 -and (Test-Hash (Join-Path $folder 'llama-server-impl.dll') $llama.ServerSha256)) {
        Write-Host 'llama.cpp is already there.'
    } else {
        Write-Host 'Getting llama.cpp (31 MB)...'
        New-Item -ItemType Directory -Force $temp | Out-Null
        $zip = Join-Path $temp 'llama.zip'
        Get-Checked $llama.Url $llama.Sha256 $zip
        $unpacked = Join-Path $temp 'llama'
        Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
        Get-ChildItem $unpacked | Where-Object { $_.Name -notin $llama.Files } | Remove-Item -Recurse -Force
        $missing = @($llama.Files | Where-Object { -not (Test-Path (Join-Path $unpacked $_)) })
        if ($missing.Count -gt 0) { throw "Missing in the llama.cpp download: $($missing -join ', ')" }
        if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }
        Move-Item $unpacked $folder
    }
}
finally {
    if (Test-Path $temp) { Remove-Item -Recurse -Force $temp }
}
