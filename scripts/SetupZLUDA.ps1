# Windows PowerShell 5.1用。配布済みの環境ではネットワークに接続しない。
$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'zluda'
$rocmBin = Join-Path $root 'rocm\bin'
$amd = 'https://stable.repo.amd.com/rocm/whl-next'
$version = '10.2.0'

function Install-ZludaComponent($Url, $Sha256, $Destination, $Files, $WheelDir) {
    # ZLUDAは起動に必要な代表ファイル、ROCmは使用するDLLすべてを確認する。
    $missing = @($Files | Where-Object { -not [IO.File]::Exists((Join-Path $Destination $_)) })
    if (!$missing.Count) { return }

    $temp = Join-Path $env:TEMP ([IO.Path]::GetRandomFileName())
    $archive = Join-Path $temp 'download.zip'
    $stage = Join-Path $temp 'zluda'
    New-Item -ItemType Directory -Path $temp | Out-Null
    try {
        Write-Host "ダウンロード中: $Url"
        & curl.exe --fail --location --proto '=https' --progress-bar --output $archive $Url
        if ($LASTEXITCODE -ne 0) { throw "ダウンロード失敗: $Url" }
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Sha256) {
            throw "SHA-256が一致しません: $Url"
        }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        if ($WheelDir) {
            # whlはZIP形式。大きなSDK全体を展開せず、必要なDLLだけを取り出す。
            [IO.Directory]::CreateDirectory($stage) | Out-Null
            $zip = [IO.Compression.ZipFile]::OpenRead($archive)
            try {
                foreach ($name in $Files) {
                    $entry = $zip.GetEntry("$WheelDir/bin/$name")
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $stage $name))
                }
            } finally {
                $zip.Dispose()
            }
            # 旧版と同名のDLLも同じwhlの版に揃える。途中で失敗しても再検出できるよう、不足分を最後に配置する。
            [IO.Directory]::CreateDirectory($Destination) | Out-Null
            $existing = @($Files | Where-Object { $_ -notin $missing })
            foreach ($name in ($existing + $missing)) {
                [IO.File]::Copy((Join-Path $stage $name), (Join-Path $Destination $name), $true)
            }
            return
        }
        # ZLUDAは手動で配置済みのファイルを保持する。
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $temp)
        foreach ($file in Get-ChildItem -LiteralPath $stage -File -Recurse) {
            $target = Join-Path $Destination $file.FullName.Substring($stage.Length + 1)
            if ([IO.File]::Exists($target)) { continue }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.File]::Copy($file.FullName, $target)
        }
    } finally {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}

Install-ZludaComponent 'https://github.com/vosen/ZLUDA/releases/download/v7-preview.25/zluda-windows-e9959ef.zip' `
    'AC2AB1B6797482C57502900665A07DE8DBE68D50FC077533D6DF2322ECE11149' $root `
    @('zluda.exe', 'nvcuda.dll', 'zluda_redirect.dll', 'zluda64_server.exe', 'ptxas.exe')
Install-ZludaComponent "$amd/rocm-sdk-core/rocm_sdk_core-$version-py3-none-win_amd64.whl" `
    '29BEE175603F9FEE6824027ADF227A994BE77E34D398F1700A817CBD17AA722F' $rocmBin `
    @('amdhip64_7.dll', 'amd_comgr.dll', 'rocm_kpack.dll', 'hiprtc0717.dll', 'hiprtc-builtins0717.dll') '_rocm_sdk_core'
Install-ZludaComponent "$amd/rocm-sdk-libraries/rocm_sdk_libraries-$version-py3-none-win_amd64.whl" `
    '68371E193500750F3B6B5F441097457C15204DC6EDCCD6DC808E8AA40C9D0CA6' $rocmBin `
    @('hipfft.dll', 'libhipblaslt.dll', 'libtensilelite-host.dll', 'origami.dll', 'rocblas.dll', 'rocfft.dll', 'rocrand.dll', 'rocsparse.dll') '_rocm_sdk_libraries'
