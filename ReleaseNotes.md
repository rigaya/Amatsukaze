# Amatsukaze Release Notes

## 1.1.2.0

- Windows版でZLUDAを使ったAMD GPUでのCUDAフィルタの実行に対応。
  Windows版にZLUDAの自動セットアップと起動用バッチ(AmatsukazeZLUDA.bat)を追加。
- 10bit映像のチャプター解析時に、映像を8bitに変換してからchapter_exeに渡すように修正。
- Windows版のエンコード後の動作に「プログラム終了」を追加。
- AviSynthCUDAFiltersを0.7.6に更新。
- Windows版に同梱のMSVCランタイムを更新。
- 同梱の実行ファイルを更新。

## 1.1.1.10

- VCEEncの`--dynamic-rc`に対応。通常出力でもCMビットレート倍率を適用できるように。
- ロゴ解析結果を入力TSと同じディレクトリのamt_analysis.datに保存し、再利用できるように。( #54 ) by @kiyuu
- chapter_exeの解析結果を入力TSと同じディレクトリに出力する設定を追加。( #57 ) by @kiyuu
- CM解析を再実行したとき、処理中のTrimAdjustが前回のログを開く問題を修正。( #55 ) by @kiyuu
- CM解析で章が0件のときにチャプター作成で落ちる問題を修正。
- チェック・解析のみの完了と、CM解析系の完了の背景色を変更。
- 同梱の実行ファイルを更新。
