# create-release-note

これから作成する新しいバージョンのユーザーに影響のある更新履歴を作成するタスクである。
なるべくひとつの更新については、git logのメッセージを使用して、簡潔に記載する。
ただし、わかりにくい場合は少し改変や追記を行う。

バージョン番号の指定がなければユーザーに質問する。

すでに更新内容の記載がある場合は、重複しないように更新する。

- 前のタグから最新版までのgit logから、更新内容を抽出する。
  - ユーザーに影響なさそうな小変更は無視すること。
  - githubのissue (#xxx)が含まれる変更は必ず含めること。
  - githubのpull requestのmerge commitに関しては、その内容をまとめて最低1件として必ず含めること。

- 日本語出力では、英単語・オプション名と日本語の間にスペースを入れない。
  - NG: `--vpp-nnedi` に planes 指定を追加。
  - OK: `--vpp-nnedi`にplanes指定を追加。
  - NG: `--vpp-onnx` に SDR to HDR モデル対応を追加。
  - OK: `--vpp-onnx`にSDR to HDRモデル対応を追加。
  - 例外: 英語句内部のスペースはそのまま (`SDR to HDR`, `Phase 2`)

- 収集した内容に基づき下記4点の記述を行う。
  
  - ReleaseNotes.md の上部に、指定のバージョン番号を見出しにして更新内容を日本語で書く。
  　　例: ロゴ解析結果をresume.datから再利用できるように。
    - githubのissue (#xxx)が含まれる変更は下記のように記載する
      例: ロゴ解析結果をresume.datから再利用できるように。 ( #xxx )
    - githubの作者 yyy によるpull request (#xxx)が含まれる変更は下記のように記載する
      例: ロゴ解析結果をresume.datから再利用できるように。 ( #xxx ) by @yyy
  
  - ブログに記載する文章例を作成する。
    - QSVEnc/QSVEnc_readme.txt に記載した内容をHTML形式で記載。
    - タイトルを `Amatsukaze 改造版 <バージョン番号>`で記載
    - 各項目については、見出しとして扱う必要はなく、`<strong>- XXXという機能を追加。</strong>`などのようにすること。

    - githubのissueやpull request (#xxx)が含まれる変更は下記のように記載する
      例1
      ```
      <strong>- ロゴ解析結果をresume.datから再利用できるように。</strong>
      <a class=blue href="https://github.com/rigaya/Amatsukaze/issues/xxx" target="_blank" title="ご指摘いただいた問題">ご指摘いただいた問題</a>の修正。
      ```
      例2
      ```
      <strong>- ロゴ解析結果をresume.datから再利用できるように。</strong>
      <a class=blue href="https://github.com/rigaya/Amatsukaze/issues/xxx" target="_blank" title="ご要望いただいた機能">ご要望いただいた機能</a>の追加。
      ```

    - `<br>`は使用せず、かわりに通常の改行を用いること。
    - 最後に下記を記載する。
      ```
      <hr size="1" />
      <a href="javascript:void(0);" onclick="javascript:openDownloadUrl('Amatsukaze',0);" title="Amatsukaze ダウンロード"><strong><u>Amatsukaze ダウンロード>></u></strong></a>
      
      <a href="javascript:void(0);" onclick="javascript:openDownloadUrl('AvisynthCUDAFilters',0);" title="AviSynthCUDAFilters ダウンロード"><strong><u>AviSynthCUDAFilters ダウンロード>></u></      strong></a>
      
      <hr size="1" />
      ```

