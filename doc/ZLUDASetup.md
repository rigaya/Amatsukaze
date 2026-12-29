# WindowsでZLUDAを使う

Windows版Amatsukazeを展開し、展開先直下の`AmatsukazeZLUDA.bat`を実行します。初回はZLUDAとROCmの必要なファイル（ダウンロード約1GB）を自動取得し、SHA-256を照合してから起動します。次回以降は必要なファイルが揃っていればダウンロードしません。

## 手動でセットアップする場合

Radeon RX 7900 XTでZLUDA v7-preview.25とROCm 10.2.0の組み合わせを確認しました。以下のパスはAmatsukazeの展開先（`exe_files`があるフォルダー）を基準とします。

1. [ZLUDA v7-preview.25（Windows版）](https://github.com/vosen/ZLUDA/releases/download/v7-preview.25/zluda-windows-e9959ef.zip)を展開し、`zluda`フォルダーごと`exe_files`と同じ階層に置きます。
2. `zluda\rocm`フォルダーを作成します。以下のROCm 10.2.0の`.whl`ファイルをZIPとして開き、表のDLLをすべて`zluda\rocm`にコピーします。

| ダウンロード | 展開元 | コピーするDLL |
|---|---|---|
| [rocm-sdk-core](https://stable.repo.amd.com/rocm/whl-next/rocm-sdk-core/rocm_sdk_core-10.2.0-py3-none-win_amd64.whl) | `_rocm_sdk_core\bin` | `hiprtc0717.dll`、`hiprtc-builtins0717.dll` |
| [rocm-sdk-libraries](https://stable.repo.amd.com/rocm/whl-next/rocm-sdk-libraries/rocm_sdk_libraries-10.2.0-py3-none-win_amd64.whl) | `_rocm_sdk_libraries\bin` | `hipfft.dll`、`libhipblaslt.dll`、`libtensilelite-host.dll`、`origami.dll`、`rocblas.dll`、`rocfft.dll`、`rocrand.dll`、`rocsparse.dll` |
