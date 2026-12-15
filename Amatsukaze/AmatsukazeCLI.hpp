/**
* Amtasukaze Command Line Interface
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/
#pragma once

#include <time.h>
#include <climits>
#include <algorithm>
#include <mutex>
#include "TranscodeManager.h"
#include "AmatsukazeTestImpl.h"
#include "Version.h"

// MSVCのマルチバイトはUnicodeでないので文字列操作に適さないのでwchar_tで文字列操作をする

#if defined(_WIN32) || defined(_WIN64)
#define AMATSUKAZECLI_HELP_NICOASS_LINE _T("  --nicoass <パス>     NicoConvASSへのパス\n")
#else
#define AMATSUKAZECLI_HELP_NICOASS_LINE _T("  --nicoass <パス>     nicojk_assへのパス（互換オプション）\n")
#endif
#define AMATSUKAZECLI_HELP_NICOJKASS_LINE _T("  --nicojkass <パス>   nicojk_assの実行ファイル(.pyならPythonで実行)へのパス\n")

static void printCopyright() {
    PRINTF(
        "Amatsukaze - Automated MPEG2-TS Transcoder %s (%s %s)\n"
        "Copyright (c) 2017-2019 Nekopanda\n", AMATSUKAZE_VERSION, __DATE__, __TIME__);
}

static void printTStderr(const tstring& str) {
#if defined(_WIN32) || defined(_WIN64)
    const auto text = tchar_to_string(str, GetACP());
    fwrite(text.data(), 1, text.size(), stderr);
#else
    fwrite(str.data(), sizeof(tchar), str.size(), stderr);
#endif
    fflush(stderr);
}

static void printHelp(const tchar* bin) {
    static const tstring helpText = tstring(_T(
        " <オプション> -i <input.ts> -o <output.mp4>\n"
        "オプション []はデフォルト値 \n"
        "  -i|--input  <パス>  入力ファイルパス\n"
        "  -o|--output <パス>  出力ファイルパス\n"
        "  -s|--serviceid <数値> 処理するサービスIDを指定[]\n"
        "  -w|--work   <パス>  一時ファイルパス[./]\n"
        "  -et|--encoder-type <タイプ>  使用エンコーダタイプ[x264]\n"
        "                      対応エンコーダ: x264,x265,QSVEnc,NVEnc,VCEEnc,SVT-AV1,x262\n"
        "  -e|--encoder <パス> エンコーダパス[x264.exe]\n"
        "  -eo|--encoder-option <オプション> エンコーダへ渡すオプション[]\n"
        "                      入力ファイルの解像度、アスペクト比、インタレースフラグ、\n"
        "                      フレームレート、カラーマトリクス等は自動で追加されるので不要\n"
        "  -eft|--encoder-filter-type <タイプ> フィルタとして使用するエンコーダタイプ[]\n"
        "  -ef |--encoder-filter <パス> フィルタとして使用するエンコーダのパス[]\n"
        "  -efo|--encoder-filter-option <オプション> エンコーダフィルタへ渡すオプション[]\n"
        "  -efd|--encoder-filter-deint エンコーダフィルタでインタレース解除を行う\n"
        "  --muxer-add-encoder-cmd  mp4/mkv出力時にコンテナにエンコーダ名と追加オプションを記録する\n"
        "  --sar-in-container-only  SAR比をエンコーダに渡さず、mp4/mkvコンテナのみに記録する\n"
        "  --enc-parallel <数値>  エンコード分割並列数[1]\n"
        "  --min-output-duration <秒> 指定秒数未満の短い区間を出力しない。0は5秒として扱う[5]\n"
        "  --sar w:h           SAR比の上書き (SVT-AV1使用時または --sar-in-container-only 有効時のみ有効)\n"
        "  -b|--bitrate a:b:f  ビットレート計算式 映像ビットレートkbps = f*(a*s+b)\n"
        "                      sは入力映像ビットレート、fは入力がH264の場合は入力されたfだが、\n"
        "                      入力がMPEG2の場合はf=1とする\n"
        "                      指定がない場合はビットレートオプションを追加しない\n"
        "  -bcm|--bitrate-cm <float>   CM判定されたところのビットレート倍率\n"
        "  --cm-quality-offset <float> CM判定されたところの品質オフセット\n"
        "  --cm-cut-offset <frames> CMカット点を正の指定フレーム数だけ本編の内側にする\n"
        "                      本編のみ/前後CMカット出力に適用。--trimavs指定時は無効\n"
        "  --2pass             2passエンコード\n"
        "  --splitsub          メイン以外のフォーマットは結合しない\n"
        "  -aet|--audio-encoder-type <タイプ> 音声エンコーダ[]"
        "                      対応エンコーダ: neroAac, qaac, fdkaac, opusenc\n"
        "                      指定しなければ音声はエンコードしない\n"
        "  -ae|--audio-encoder <パス> 音声エンコーダ[]"
        "  -aeo|--audio-encoder-option <オプション> 音声エンコーダへ渡すオプション[]\n"
        "  --ignore-video-display-changes 表示領域・SARの変更では分割しない[無効]\n"
        "  --audio-format-change split|merge|separate 音声フォーマット変更時の出力方法[split]\n"
        "  -fmt|--format <フォーマット> 出力フォーマット[mp4]\n"
        "                      対応フォーマット: mp4,mkv,m2ts,ts,tsreplace\n"
        "  --use-mkv-when-sub-exists 字幕がある場合にはmkv出力を強制する\n"
        "  -m|--muxer  <パス>  L-SMASHのmuxer、mkvmerge、tsMuxeRまたはtsreplaceへのパス[muxer.exe]\n"
        "  -t|--timelineeditor  <パス>  timelineeditorへのパス（MP4でVFR出力する場合に必要）[timelineeditor.exe]\n"
        "  --mp4box <パス>     mp4boxへのパス（MP4で字幕処理する場合に必要）[mp4box.exe]\n"
        "  --mkvmerge <パス>   mkvmergeへのパス（--use-mkv-when-sub-exists使用時に必要）[mkvmerge.exe]\n"
        "  --tsreplace-remove-typed  tsreplace実行時に--remove-typedを指定する\n"
        "  --tsreplace-startup-preroll <int>  tsreplace実行時に--startup-preroll <int>(ms)を指定する[0:指定しない]\n"
        "  --mux-ts-temp        tsreplace時に入力TSの一時コピーを作成してmuxを高速化する\n"
        "  --mpeg2-partial      カット境界再エンコードを有効にする（現在はMPEG-2/x262のみ）\n"
        "  -f|--filter <パス>  フィルタAvisynthスクリプトへのパス[]\n"
        "  -pf|--postfilter <パス>  ポストフィルタAvisynthスクリプトへのパス[]\n"
        "  --mpeg2decoder <デコーダ>  MPEG2用デコーダ[default]\n"
        "                      使用可能デコーダ: default,QSV,CUVID\n"
        "  --h264decoder <デコーダ>  H264用デコーダ[default]\n"
        "                      使用可能デコーダ: default,QSV,CUVID\n"
        "  --chapter           チャプター・CM解析を行う\n"
        "  --subtitles         字幕を処理する\n"
        "  --no-pgs-sub        MKV出力時のPGS字幕生成を無効にする\n"
        "  --pgs-font <family> PGS字幕描画用フォント名[描画ライブラリの既定]\n"
        "  --nicojk            ニコニコ実況コメントを追加する\n"
        "  --logo <パス>       ロゴファイルを指定（いくつでも指定可能）\n"
        "  --erase-logo <パス> ロゴ消し用追加ロゴファイル。ロゴ消しに適用されます。（いくつでも指定可能）\n"
        "  --drcs <パス>       DRCSマッピングファイルパス\n"
        "  --ignore-no-drcsmap マッピングにないDRCS外字があっても処理を続行する\n"
        "  --ignore-no-logo    ロゴが見つからなくても処理を続行する\n"
        "  --ignore-nicojk-error ニコニコ実況取得でエラーが発生しても処理を続行する\n"
        "  --no-logo-in-cm     CM解析でロゴを使用しない\n"
        "  --no-delogo         ロゴ消しをしない（デフォルトはロゴがある場合は消します）\n"
        "  --parallel-logo-analysis auto or <数値> 並列ロゴ解析 (数値は並列数を指定)\n"
        "  --direct-logo-analysis <0|1> AVFrameから直接ロゴ解析[1]\n"
        "  --loose-logo-detection ロゴ検出判定しきい値を低くします\n"
        "  --max-fade-length <数値> ロゴの最大フェードフレーム数[16]\n"
        "  --auto-logo-detect <0|1> ロゴ不一致時に自動ロゴ検出を試行[1]\n"
        "  --auto-logo-detect-search-frames <数値> 自動ロゴ検出の検索フレーム数[10000]\n"
        "  --auto-logo-detect-div-x <数値> 自動ロゴ検出の分割数X[5]\n"
        "  --auto-logo-detect-div-y <数値> 自動ロゴ検出の分割数Y[5]\n"
        "  --auto-logo-detect-block-size <数値> 自動ロゴ検出のブロックサイズ[32]\n"
        "  --auto-logo-detect-threshold <数値> 自動ロゴ検出の閾値[12]\n"
        "  --auto-logo-detect-margin-x <数値> 自動ロゴ検出のマージンX[6]\n"
        "  --auto-logo-detect-margin-y <数値> 自動ロゴ検出のマージンY[6]\n"
        "  --chapter-exe <パス> chapter_exe.exeへのパス\n"
        "  --jls <パス>         join_logo_scp.exeへのパス\n"
        "  --jls-cmd <パス>    join_logo_scpのコマンドファイルへのパス\n"
        "  --jls-option <オプション>    join_logo_scpのコマンドファイルへのパス\n"
        "  --tsreadex <パス>    tsreadex.exeへのパス\n"
        "  --b24tovtt <パス>    b24tovtt.exeへのパス\n"
        "  --psisiarc <パス>    psisiarc.exeへのパス\n"
        "  --webvtt           WebVTTを生成する\n"
        "  --sub-mode <mode>  字幕生成モード[arib] (arib|whisper-fallback|whisper-always)\n"
        "  --whisper <パス>   whisper実行ファイルへのパス\n"
        "  --whisper-model <モデル> whisperのモデル名\n"
        "  --whisper-option <オプション> whisperへ渡す追加オプション\n"
        "  --whisper-parallel      Whisperによる字幕生成を映像エンコードと並列実行する\n"
        "  --trimavs <パス>    CMカット用Trim AVSファイルへのパス。メインファイルのCMカット出力でのみ使用される。\n"
        "  --divfile <パス>    出力分割点ファイルへのパス。メインファイルでのみ使用される。\n"
        "  --copy-trimavs      CM解析のみ実行時にTrim・分割点情報を入力ディレクトリにコピーする\n"
        "  --output-chapter-exe chapter_exeの解析結果を入力ディレクトリに<入力ファイル名>.chapter_exe<映像番号>.txtとして出力する\n"))
        + AMATSUKAZECLI_HELP_NICOASS_LINE
        + AMATSUKAZECLI_HELP_NICOJKASS_LINE
        + _T(
        "  -om|--cmoutmask <数値> 出力マスク[1]\n"
        "                      1 : 通常\n"
        "                      2 : CMをカット\n"
        "                      4 : CMのみ出力\n"
        "                      8 : 前後のCMのみカット\n"
        "                      ORも可 例) 6: 本編とCMを分離\n"
        "  --nicojk-ref <パス> 基準録画の音声に照合して実況を付ける\n"
        "  --nicojk-ref-sid <ID> 基準録画のサービスID\n"
        "  --nicojk-ref-mode replace|merge 基準のみ/対象の実況と統合[merge]\n"
        "  --nicojk-alt replace|merge 同じ回の別の局のコメントを探して使う(アニメなど。\n"
        "                      取得元の指定があればそちらを優先)\n"
        "  --nicojk-dump-dir <フォルダ> 実況の調査用に、対象の音声・本編の区間・\n"
        "                      nicojk_assのレポートなどを残す\n"
        "  --nicojk-file <パス> xml/jklのコメントを使用する\n"
        "  --nicojk-channel <jkN> 取得先チャンネル\n"
        "  --nicojk-start <時刻> コメント基準(UNIX秒/ISO8601/JST14桁)\n"
        "  --nicojk-offset <秒> 正の値でコメントを遅らせる\n"
        "  --nicojk-program-start <時刻> 録画番組開始時刻\n"
        "  --nicojk-program-title <番組名> 録画番組名(--nicojk-altで時刻から特定できない場合に使う)\n"
        "  --nicojklog         ニコニコ実況コメントをNicoJKログフォルダから優先的に取得\n"
        "                      (nicojk_assには--prefer-nicojk-log、NicoConvASSには-nicojk 1を渡します)\n"
        "  --nicojkmask <数値> ニコニコ実況コメントマスク[1]\n"
        "                      1 : 1280x720不透明\n"
        "                      2 : 1280x720半透明\n"
        "                      4 : 1920x1080不透明\n"
        "                      8 : 1920x1080半透明\n"
        "                      ORも可 例) 15: すべて出力\n"
        "  --no-remove-tmp     一時ファイルを削除せずに残す\n"
        "                      デフォルトは60fpsタイミングで生成\n"
        "  --resume-dir <パス> 保存済み一時フォルダを再利用する\n"
        "  --analysis-cache <パス> ロゴ解析結果を保存・再利用する\n"
        "                      ChapterExeとJLSは通常どおり実行する\n"
        "  --timefactor <数値>  x265やNVEncで疑似VFRレートコントロールするときの時間レートファクター[0.25]\n"
        "  --pmt-cut <数値>:<数値>  PMT変更でCM認識するときの最大CM認識時間割合。全再生時間に対する割合で指定する。\n"
        "                      例えば 0.1:0.2 とすると開始10%%までにPMT変更があった場合はそのPMT変更までをCM認識する。\n"
        "                      また終わりから20%%までにPMT変更があった場合も同様にCM認識する。[0:0]\n"
        "  -j|--json   <パス>  出力結果情報をJSON出力する場合は出力ファイルパスを指定[]\n"
        "  --mode <モード>     処理モード[ts]\n"
        "                      ts : MPGE2-TSを入力する通常エンコードモード\n"
        "                      cm : エンコードまで行わず、CM解析までで終了するモード\n"
        "                      ts_analyze : TS解析とプレビュー用素材の保存までで終了するモード\n"
        "                      drcs : マッピングのないDRCS外字画像だけ出力するモード\n"
        "                      probe_subtitles : 字幕があるか判定\n"
        "                      probe_audio : 音声フォーマットを出力\n"
        "  --resource-manager <入力パイプ>:<出力パイプ> リソース管理ホストとの通信パイプ\n"
        "  --affinity <グループ>:<マスク> CPUアフィニティ\n"
        "                      グループはプロセッサグループ（64論理コア以下のシステムでは0のみ）\n"
        "  --max-frames        probe_*モード時のみ有効。TSを見る時間を映像フレーム数で指定[9000]\n"
        "  --dump              処理途中のデータをダンプ（デバッグ用）\n");
    printTStderr(tstring(bin) + helpText);
}

static tstring getParam(int argc, const tchar* argv[], int ikey) {
    if (ikey + 1 >= argc) {
        THROWF(FormatException,
            "%" PRITSTR "オプションはパラメータが必要です", argv[ikey]);
    }
    return argv[ikey + 1];
}

static ENUM_ENCODER encoderFtomString(const tstring& str) {
    if (str == _T("x264")) {
        return ENCODER_X264;
    } else if (str == _T("x265")) {
        return ENCODER_X265;
    } else if (str == _T("qsv") || str == _T("QSVEnc")) {
        return ENCODER_QSVENC;
    } else if (str == _T("nvenc") || str == _T("NVEnc")) {
        return ENCODER_NVENC;
    } else if (str == _T("vceenc") || str == _T("VCEEnc")) {
        return ENCODER_VCEENC;
    } else if (str == _T("svt-av1") || str == _T("SVT-AV1")) {
        return ENCODER_SVTAV1;
    } else if (str == _T("x262")) {
        return ENCODER_X262;
    }
    return ENCODER_INVALID;
}

static ENUM_AUDIO_ENCODER audioEncoderFtomString(const tstring& str) {
    if (str == _T("neroAac")) {
        return AUDIO_ENCODER_NEROAAC;
    } else if (str == _T("qaac")) {
        return AUDIO_ENCODER_QAAC;
    } else if (str == _T("fdkaac")) {
        return AUDIO_ENCODER_FDKAAC;
    } else if (str == _T("opusenc")) {
        return AUDIO_ENCODER_OPUSENC;
    }
    return AUDIO_ENCODER_INVALID;
}

static DECODER_TYPE decoderFromString(const tstring& str) {
    if (str == _T("default")) {
        return DECODER_DEFAULT;
    } else if (str == _T("qsv") || str == _T("QSV")) {
        return DECODER_QSV;
    } else if (str == _T("cuvid") || str == _T("CUVID") || str == _T("nvdec") || str == _T("NVDec")) {
        return DECODER_CUVID;
    }
    return DECODER_INVALID;
}

// 整数オプションを厳密に解析する。値が空、末尾にゴミがある、intの範囲外の場合は引数エラーにする。
// 16進数 (base=16) は符号と0x接頭辞を含まない16進数字だけを受け付ける。
static int parseIntOption(const tstring& key, const tstring& value, int base = 10) {
    bool valid = !value.empty();
    long long result = 0;
    if (valid && base == 16) {
        valid = std::all_of(value.begin(), value.end(), [](tchar c) {
            return (c >= _T('0') && c <= _T('9')) || (c >= _T('a') && c <= _T('f')) || (c >= _T('A') && c <= _T('F'));
        });
    }
    if (valid) {
        try {
            size_t pos = 0;
            result = std::stoll(value, &pos, base);
            valid = pos == value.size() && result >= INT_MIN && result <= INT_MAX;
        } catch (const std::exception&) {
            valid = false;
        }
    }
    if (!valid) {
        THROWF(ArgumentException, "%" PRITSTR "の値が不正です: %" PRITSTR "", key, value);
    }
    return (int)result;
}

// 1個のオプションを解釈し、値を取る場合は引数の位置も進める。
static void parseOneOption(int argc, const tchar* argv[], int& i, Config& conf, bool& nicojk) {
    const tstring key = argv[i];

    if (key == _T("--loadv2")) {
        return; // DLLの選択時に処理済み
    }
    if (key == _T("-i") || key == _T("--input")) {
        conf.srcFilePath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--original-input-file")) {
        conf.srcFilePathOrg = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-o") || key == _T("--output")) {
        conf.outVideoPath =
            pathRemoveExtension(pathNormalize(getParam(argc, argv, i++)));
        return;
    }
    if (key == _T("--mode")) {
        conf.mode = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("-a") || key == _T("--args")) {
        conf.modeArgs = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("-w") || key == _T("--work")) {
        conf.workDir = pathNormalize(getParam(argc, argv, i++));
        if (conf.workDir.size() == 0) {
            conf.workDir = _T("./");
        }
        return;
    }
    if (key == _T("-et") || key == _T("--encoder-type")) {
        tstring arg = getParam(argc, argv, i++);
        conf.encoder = encoderFtomString(arg);
        if (conf.encoder == ENCODER_INVALID) {
            THROWF(ArgumentException, "--encoder-typeの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("-e") || key == _T("--encoder")) {
        conf.encoderPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-eo") || key == _T("--encoder-option")) {
        conf.encoderOptions = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("-eft") || key == _T("--encoder-filter-type")) {
        tstring arg = getParam(argc, argv, i++);
        conf.encoderFilter = encoderFtomString(arg);
        if (conf.encoderFilter == ENCODER_INVALID) {
            THROWF(ArgumentException, "--encoder-filter-typeの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("-ef") || key == _T("--encoder-filter")) {
        conf.encoderFilterPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-efo") || key == _T("--encoder-filter-option")) {
        conf.encoderFilterOptions = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("-efd") || key == _T("--encoder-filter-deint")) {
        conf.encoderFilterDeinterlace = true;
        return;
    }
    if (key == _T("--muxer-add-encoder-cmd")) {
        conf.muxerAddEncoderCmd = true;
        return;
    }
    if (key == _T("--sar-in-container-only")) {
        conf.sarInContainerOnly = true;
        return;
    }
    if (key == _T("--enc-parallel")) {
        const auto arg = getParam(argc, argv, i++);
        int parallel = parseIntOption(key, arg);
        if (parallel < 1) {
            THROWF(ArgumentException, "--enc-parallelには1以上の値を指定してください");
        }
        conf.encoderParallel = parallel;
        return;
    }
    if (key == _T("--min-output-duration")) {
        conf.minOutputDuration = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--sar")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%d:%d"), &conf.userSAR.first, &conf.userSAR.second);
        if (ret < 2) {
            THROWF(ArgumentException, "--sarの指定が間違っています");
        }
        return;
    }
    if (key == _T("-aet") || key == _T("--audio-encoder-type")) {
        tstring arg = getParam(argc, argv, i++);
        conf.audioEncoder = audioEncoderFtomString(arg);
        if (conf.audioEncoder == AUDIO_ENCODER_INVALID) {
            THROWF(ArgumentException, "--audio-encoder-typeの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("--ignore-video-display-changes")) {
        conf.ignoreVideoDisplayChanges = true;
        return;
    }
    if (key == _T("--audio-format-change")) {
        const tstring arg = getParam(argc, argv, i++);
        if (arg == _T("split")) {
            conf.audioFormatChangeMode = AFC_SPLIT;
        } else if (arg == _T("merge")) {
            conf.audioFormatChangeMode = AFC_MERGE;
        } else if (arg == _T("separate")) {
            conf.audioFormatChangeMode = AFC_SEPARATE;
        } else {
            THROW(ArgumentException, "--audio-format-changeにはsplit、merge、separateを指定してください");
        }
        return;
    }
    if (key == _T("-ae") || key == _T("--audio-encoder")) {
        conf.audioEncoderPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-aeo") || key == _T("--audio-encoder-option")) {
        conf.audioEncoderOptions = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("-ab") || key == _T("--audio-bitrate")) {
        conf.audioBitrateInKbps = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-b") || key == _T("--bitrate")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%lf:%lf:%lf:%lf"),
            &conf.bitrate.a, &conf.bitrate.b, &conf.bitrate.h264, &conf.bitrate.h265);
        if (ret < 3) {
            THROWF(ArgumentException, "--bitrateの指定が間違っています");
        }
        if (ret <= 3) {
            conf.bitrate.h265 = 2;
        }
        conf.autoBitrate = true;
        return;
    }
    if (key == _T("-bcm") || key == _T("--bitrate-cm")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%lf"), &conf.bitrateCM);
        if (ret == 0) {
            THROWF(ArgumentException, "--bitrate-cmの指定が間違っています");
        }
        return;
    }
    if (key == _T("--cm-quality-offset")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%lf"), &conf.cmQualityOffset);
        if (ret == 0) {
            THROWF(ArgumentException, "--cm-quality-offsetの指定が間違っています");
        }
        return;
    }
    if (key == _T("--cm-cut-offset")) {
        conf.cmCutOffsetFrames = parseIntOption(key, getParam(argc, argv, i++));
        if (conf.cmCutOffsetFrames <= 0) {
            THROWF(ArgumentException, "--cm-cut-offsetには正のフレーム数を指定してください");
        }
        return;
    }
    if (key == _T("--2pass")) {
        conf.twoPass = true;
        return;
    }
    if (key == _T("--splitsub")) {
        conf.splitSub = true;
        return;
    }
    if (key == _T("-fmt") || key == _T("--format")) {
        const auto arg = getParam(argc, argv, i++);
        if (arg == _T("mp4")) {
            conf.format = FORMAT_MP4;
        } else if (arg == _T("mkv")) {
            conf.format = FORMAT_MKV;
        } else if (arg == _T("m2ts")) {
            conf.format = FORMAT_M2TS;
        } else if (arg == _T("ts")) {
            conf.format = FORMAT_TS;
        } else if (arg == _T("tsreplace")) {
            conf.format = FORMAT_TSREPLACE;
        } else {
            THROWF(ArgumentException, "--formatの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("--tsreplace-remove-typed")) {
        conf.tsreplaceRemoveTypeD = true;
        return;
    }
    if (key == _T("--tsreplace-startup-preroll")) {
        conf.tsreplaceStartupPreroll = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--mux-ts-temp")) {
        conf.muxTsTemp = true;
        return;
    }
    if (key == _T("--use-mkv-when-sub-exists")) {
        conf.useMKVWhenSubExist = true;
        return;
    }
    if (key == _T("--mpeg2-partial")) {
        conf.mpeg2Partial = true;
        return;
    }
    if (key == _T("--chapter")) {
        conf.chapter = true;
        return;
    }
    if (key == _T("--output-chapter")) {
        conf.outputChapter = true;
        return;
    }
    if (key == _T("--subtitles")) {
        conf.subtitles = true;
        return;
    }
    if (key == _T("--no-pgs-sub")) {
        conf.pgsSub = false;
        return;
    }
    if (key == _T("--pgs-font")) {
        conf.pgsFontFamily = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--nicojk")) {
        nicojk = true;
        return;
    }
    if (key == _T("-m") || key == _T("--muxer")) {
        conf.muxerPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-t") || key == _T("--timelineeditor")) {
        conf.timelineditorPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--mp4box")) {
        conf.mp4boxPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--mkvmerge")) {
        conf.mkvmergePath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-j") || key == _T("--json")) {
        conf.outInfoJsonPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-f") || key == _T("--filter")) {
        conf.filterScriptPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-pf") || key == _T("--postfilter")) {
        conf.postFilterScriptPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("-s") || key == _T("--serviceid") || key == _T("--serivceid")) { // --serivceid は旧来の綴り誤りで互換のために残す
        tstring sidstr = getParam(argc, argv, i++);
        if (sidstr.size() > 2 && (sidstr.substr(0, 2) == _T("0x") || sidstr.substr(0, 2) == _T("0X"))) {
            // 16進
            conf.serviceId = parseIntOption(key, sidstr.substr(2), 16);
        } else {
            // 10進
            conf.serviceId = parseIntOption(key, sidstr);
        }
        return;
    }
    if (key == _T("--mpeg2decoder")) {
        tstring arg = getParam(argc, argv, i++);
        conf.decoderSetting.mpeg2 = decoderFromString(arg);
        if (conf.decoderSetting.mpeg2 == DECODER_INVALID) {
            THROWF(ArgumentException, "--mpeg2decoderの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("--h264decoder")) {
        tstring arg = getParam(argc, argv, i++);
        conf.decoderSetting.h264 = decoderFromString(arg);
        if (conf.decoderSetting.h264 == DECODER_INVALID) {
            THROWF(ArgumentException, "--h264decoderの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("--hevcdecoder")) {
        tstring arg = getParam(argc, argv, i++);
        conf.decoderSetting.hevc = decoderFromString(arg);
        if (conf.decoderSetting.hevc == DECODER_INVALID) {
            THROWF(ArgumentException, "--hevcdecoderの指定が間違っています: %" PRITSTR "", arg);
        }
        return;
    }
    if (key == _T("-eb") || key == _T("--encode-buffer")) {
        conf.numEncodeBufferFrames = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--ignore-no-logo")) {
        conf.ignoreNoLogo = true;
        return;
    }
    if (key == _T("--ignore-no-drcsmap")) {
        conf.ignoreNoDrcsMap = true;
        return;
    }
    if (key == _T("--ignore-nicojk-error")) {
        conf.ignoreNicoJKError = true;
        return;
    }
    if (key == _T("--no-logo-in-cm")) {
        conf.noLogoInCM = true;
        return;
    }
    if (key == _T("--loose-logo-detection")) {
        conf.looseLogoDetection = true;
        return;
    }
    if (key == _T("--max-fade-length")) {
        conf.maxFadeLength = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--no-delogo")) {
        conf.noDelogo = true;
        return;
    }
    if (key == _T("--parallel-logo-analysis")) {
        const auto arg = getParam(argc, argv, i++);
        conf.parallelLogoAnalysis = true;
        conf.numParallelLogoAnalysis = (arg == _T("auto")) ? 0 : parseIntOption(key, arg);
        return;
    }
    if (key == _T("--direct-logo-analysis")) {
        conf.directLogoAnalysis = parseIntOption(key, getParam(argc, argv, i++)) != 0;
        return;
    }
    if (key == _T("--auto-logo-detect")) {
        conf.autoLogoDetect = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-search-frames")) {
        conf.autoLogoDetectSearchFrames = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-div-x")) {
        conf.autoLogoDetectDivX = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-div-y")) {
        conf.autoLogoDetectDivY = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-block-size")) {
        conf.autoLogoDetectBlockSize = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-threshold")) {
        conf.autoLogoDetectThreshold = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-margin-x")) {
        conf.autoLogoDetectMarginX = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--auto-logo-detect-margin-y")) {
        conf.autoLogoDetectMarginY = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--timefactor")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%lf"), &conf.x265TimeFactor);
        if (ret == 0) {
            THROWF(ArgumentException, "--timefactorの指定が間違っています");
        }
        return;
    }
    if (key == _T("--logo")) {
        conf.logoPath.push_back(pathNormalize(getParam(argc, argv, i++)));
        return;
    }
    if (key == _T("--erase-logo")) {
        conf.eraseLogoPath.push_back(pathNormalize(getParam(argc, argv, i++)));
        return;
    }
    if (key == _T("--drcs")) {
        auto path = pathNormalize(getParam(argc, argv, i++));
        conf.drcsMapPath = path;
        conf.drcsOutPath = pathGetDirectory(path);
        if (conf.drcsOutPath.size() == 0) {
            conf.drcsOutPath = _T(".");
        }
        return;
    }
    if (key == _T("--chapter-exe")) {
        conf.chapterExePath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--chapter-exe-options")) {
        conf.chapterExeOptions = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--jls")) {
        conf.joinLogoScpPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--jls-cmd")) {
        conf.joinLogoScpCmdPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--jls-option")) {
        conf.joinLogoScpOptions = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--tsreadex")) {
        conf.tsreadexPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--b24tovtt")) {
        conf.b24tovttPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--psisiarc")) {
        conf.psisiarcPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--trimavs")) {
        conf.trimavsPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--divfile")) {
        conf.divFilePath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--resume-dir")) {
        conf.resumeDir = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--analysis-cache")) {
        conf.analysisCachePath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--copy-trimavs")) {
        conf.copyTrimAVS = true;
        return;
    }
    if (key == _T("--output-chapter-exe")) {
        conf.outputChapterExe = true;
        return;
    }
    if (key == _T("--nicoass")) {
#if defined(_WIN32) || defined(_WIN64)
        conf.nicoConvAssPath = pathNormalize(getParam(argc, argv, i++));
        conf.nicoConvAssSpecified = true;
#else
        // Linux では旧オプションも nicojk_ass の指定として扱う
        conf.nicoJKAssPath = pathNormalize(getParam(argc, argv, i++));
#endif
        return;
    }
    if (key == _T("--nicojk-ref")) {
        conf.nicoJKSource.ref = pathNormalize(getParam(argc, argv, i++));
        if (conf.nicoJKSource.ref.empty()) THROW(ArgumentException, "基準録画が空です");
        conf.nicoJKSource.specified = true;
        return;
    }
    if (key == _T("--nicojk-ref-sid")) {
        const int sid = parseIntOption(key, getParam(argc, argv, i++));
        if (sid <= 0 || sid > 65535) THROW(ArgumentException, "基準のサービスIDが不正です");
        conf.nicoJKSource.refSid = sid;
        return;
    }
    if (key == _T("--nicojk-ref-mode")) {
        conf.nicoJKSource.refMode = ParseNicoJKRefMode(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--nicojk-alt")) {
        conf.nicoJKSource.alt = ParseNicoJKRefMode(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--nicojk-dump-dir")) {
        conf.nicoJKSource.dumpDir = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--nicojk-file")) {
        conf.nicoJKSource.file = pathNormalize(getParam(argc, argv, i++));
        if (conf.nicoJKSource.file.empty()) THROW(ArgumentException, "実況ファイルが空です");
        conf.nicoJKSource.specified = conf.nicoJKSource.strictFile = true;
        return;
    }
    if (key == _T("--nicojk-channel")) {
        conf.nicoJKSource.channel = ParseNicoJKChannel(getParam(argc, argv, i++));
        conf.nicoJKSource.specified = true;
        return;
    }
    if (key == _T("--nicojk-start")) {
        conf.nicoJKSource.start = ParseNicoJKTime(getParam(argc, argv, i++));
        conf.nicoJKSource.specified = true;
        return;
    }
    if (key == _T("--nicojk-offset")) {
        conf.nicoJKSource.offset = ParseNicoJKOffset(getParam(argc, argv, i++));
        conf.nicoJKSource.specified = true;
        return;
    }
    if (key == _T("--nicojk-program-title")) {
        conf.nicoJKSource.programTitle = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--nicojk-program-start")) {
        conf.nicoJKSource.programStart = ParseNicoJKTime(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--nicojkass")) {
        conf.nicoJKAssPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--webvtt")) {
        conf.webvtt = true;
        return;
    }
    if (key == _T("--sub-mode")) {
        const auto arg = getParam(argc, argv, i++);
        if (arg == _T("arib")) conf.subtitleMode = SUBMODE_ARIB;
        else if (arg == _T("whisper-fallback")) conf.subtitleMode = SUBMODE_WHISPER_FALLBACK;
        else if (arg == _T("whisper-always")) conf.subtitleMode = SUBMODE_WHISPER_ALWAYS;
        else THROWF(ArgumentException, "--sub-modeの指定が間違っています");
        return;
    }
    if (key == _T("--whisper")) {
        conf.whisperPath = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--whisper-model")) {
        conf.whisperModel = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--whisper-option")) {
        conf.whisperOption = getParam(argc, argv, i++);
        return;
    }
    if (key == _T("--whisper-parallel")) {
        conf.whisperParallel = true;
        return;
    }
    if (key == _T("--nicojklog")) {
        conf.useNicoJKLog = true;
        return;
    }
    if (key == _T("-om") || key == _T("--cmoutmask")) {
        conf.cmoutmask = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--nicojkmask")) {
        conf.nicojkmask = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--dump")) {
        conf.dumpStreamInfo = true;
        return;
    }
    if (key == _T("--systemavsplugin")) {
        conf.systemAvsPlugin = true;
        return;
    }
    if (key == _T("--no-remove-tmp")) {
        conf.noRemoveTmp = true;
        return;
    }
    if (key == _T("--dump-filter")) {
        conf.dumpFilter = true;
        return;
    }
    if (key == _T("--resource-manager")) {
        const auto arg = getParam(argc, argv, i++);
#if defined(_WIN32) || defined(_WIN64)
        size_t inPipe, outPipe;
        int ret = sscanfT(arg.c_str(), _T("%zu:%zu"), &inPipe, &outPipe);
#else
        int inPipe, outPipe;
        int ret = sscanfT(arg.c_str(), _T("%d:%d"), &inPipe, &outPipe);
#endif
        if (ret < 2) {
            THROWF(ArgumentException, "--resource-managerの指定が間違っています");
        }
        conf.inPipe = (pipe_handle_t)inPipe;
        conf.outPipe = (pipe_handle_t)outPipe;
        return;
    }
    if (key == _T("--affinity")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%d:%lld"), &conf.affinityGroup, &conf.affinityMask);
        if (ret < 2) {
            THROWF(ArgumentException, "--affinityの指定が間違っています");
        }
        return;
    }
    if (key == _T("--max-frames")) {
        conf.maxframes = parseIntOption(key, getParam(argc, argv, i++));
        return;
    }
    if (key == _T("--pmt-cut")) {
        const auto arg = getParam(argc, argv, i++);
        int ret = sscanfT(arg.c_str(), _T("%lf:%lf"),
            &conf.pmtCutSideRate[0], &conf.pmtCutSideRate[1]);
        if (ret < 2) {
            THROWF(ArgumentException, "--pmt-cutの指定が間違っています");
        }
        return;
    }
    if (key == _T("--print-prefix")) {
        const auto arg = getParam(argc, argv, i++);
        if (arg == _T("default")) {
            conf.printPrefix = AMT_PREFIX_DEFAULT;
        } else if (arg == _T("time")) {
            conf.printPrefix = AMT_PREFIX_TIME;
        } else {
            THROWF(ArgumentException, "--print-prefixの指定が間違っています");
        }
        return;
    }
    if (key == _T("--exclusive-bat-exec")) {
        conf.exclusiveBatExec = true;
        return;
    }
    if (key == _T("--pre-enc-bat")) {
        conf.preEncBatchFile = pathNormalize(getParam(argc, argv, i++));
        return;
    }
    if (key.empty()) {
        return;
    }
    THROWF(FormatException, "不明なオプション: %s", key.c_str());
}

using ResolveCliExecutable = tstring (*)(const tstring&);

static std::unique_ptr<ConfigWrapper> parseArgs(AMTContext& ctx, int argc, const tchar* argv[],
    ResolveCliExecutable resolveExecutable = SearchExe) {
#if defined(_WIN32) || defined(_WIN64)
    tstring exeAppendix = _T(".exe");
#else
    tstring exeAppendix = _T("");
#endif
    tstring moduleDir = pathNormalize(GetModuleDirectory());
    Config conf = Config();
    conf.workDir = _T("./");
    conf.encoderOptions = _T("");
    conf.encoderFilter = ENCODER_INVALID;
    conf.encoderFilterPath = _T("");
    conf.encoderFilterOptions = _T("");
    conf.encoderFilterDeinterlace = false;
    conf.muxerAddEncoderCmd = false;
    conf.sarInContainerOnly = false;
    conf.encoderPath = _T("x264") + exeAppendix;
    conf.timelineditorPath = _T("timelineeditor") + exeAppendix;
    conf.mp4boxPath = _T("MP4Box") + exeAppendix;
    conf.mkvmergePath = _T("mkvmerge") + exeAppendix;
    conf.chapterExePath = _T("chapter_exe") + exeAppendix;
    conf.joinLogoScpPath = _T("join_logo_scp") + exeAppendix;
    conf.tsreadexPath = _T("tsreadex") + exeAppendix;
    conf.b24tovttPath = _T("b24tovtt") + exeAppendix;
    conf.psisiarcPath = _T("psisiarc") + exeAppendix;
#if defined(_WIN32) || defined(_WIN64)
    // Windows: NicoConvASS.exe を使用
    conf.nicoConvAssPath = _T("NicoConvASS") + exeAppendix;
    conf.nicoJKAssPath = _T("");
#else
    conf.nicoConvAssPath = _T("");
    // Linux: 同梱の実行ファイル nicojk_ass を使用
    // カレントディレクトリの同名フォルダと取り違えないよう、実行モジュールのフォルダを明示する
    conf.nicoJKAssPath = moduleDir + _T("/nicojk_ass") + exeAppendix;
#endif
    conf.muxerPath = _T("muxer") + exeAppendix;
    conf.nicoConvChSidPath = _T("ch_sid.txt");
    conf.drcsOutPath = moduleDir + _T("/../drcs");
    conf.drcsMapPath = conf.drcsOutPath + _T("/drcs_map.txt");
    conf.joinLogoScpCmdPath = moduleDir + _T("/../JL/JL_標準.txt");
    conf.mode = _T("ts");
    conf.modeArgs = _T("");
    conf.userSAR = { 0, 0 };
    conf.bitrateCM = 1.0;
    conf.cmQualityOffset = 0.0;
    conf.cmCutOffsetFrames = 0;
    conf.x265TimeFactor = 0.25;
    conf.serviceId = -1;
    conf.cmoutmask = 1;
    conf.nicojkmask = 1;
    conf.maxframes = 30 * 300;
    conf.inPipe = INVALID_HANDLE_VALUE;
    conf.outPipe = INVALID_HANDLE_VALUE;
    conf.maxFadeLength = 16;
    conf.autoLogoDetect = 1;
    conf.autoLogoDetectSearchFrames = 10000;
    conf.autoLogoDetectDivX = 5;
    conf.autoLogoDetectDivY = 5;
    conf.autoLogoDetectBlockSize = 32;
    conf.autoLogoDetectThreshold = 12;
    conf.autoLogoDetectMarginX = 6;
    conf.autoLogoDetectMarginY = 6;
    conf.numEncodeBufferFrames = 16;
    conf.encoderParallel = 1;
    conf.minOutputDuration = 5;
    conf.parallelLogoAnalysis = false;
    conf.numParallelLogoAnalysis = 0;
    conf.directLogoAnalysis = true;
    conf.tsreplaceRemoveTypeD = false;
    conf.tsreplaceStartupPreroll = 0;
    conf.muxTsTemp = false;
    conf.useMKVWhenSubExist = false;
    conf.pgsSub = true;
    conf.pgsFontFamily.clear();
    conf.mpeg2Partial = false;
    conf.outputChapter = false;
    bool nicojk = false;
    conf.webvtt = false;
    conf.subtitleMode = SUBMODE_ARIB;
    conf.whisperPath = _T("");
    conf.whisperModel = _T("");
    conf.whisperOption = _T("");
    conf.whisperParallel = false;
    conf.copyTrimAVS = false;
    conf.outputChapterExe = false;
    conf.noLogoInCM = false;

    for (int i = 1; i < argc; i++) {
        parseOneOption(argc, argv, i, conf, nicojk);
    }

    const bool tsAnalyzeOnly = conf.mode == TS_ANALYZE_MODE;
    if (tsAnalyzeOnly) {
        conf.noRemoveTmp = true;
    }

    ValidateNicoJKReference(conf.nicoJKSource);
    if (!nicojk) {
        conf.nicojkmask = 0;
    }

    if (!tsAnalyzeOnly && conf.encoder == ENCODER_X262
        && conf.format != FORMAT_MKV && conf.format != FORMAT_TSREPLACE) {
        THROW(ArgumentException, "x262はMKVまたはTS (replace)出力でのみ使用できます");
    }

    if (!tsAnalyzeOnly && conf.mpeg2Partial) {
        if (conf.encoder != ENCODER_X262 || conf.format != FORMAT_TSREPLACE) {
            THROW(ArgumentException, "--mpeg2-partialにはx262とTS (replace)出力が必要です");
        }
        const int nonCmMask = 1 << CMTYPE_NONCM;
        const int cmMask = 1 << CMTYPE_CM;
        const int edgeTrimMask = 1 << CMTYPE_EDGE_TRIM;
        const bool supportedOutput = conf.cmoutmask == nonCmMask
            || conf.cmoutmask == cmMask
            || conf.cmoutmask == (nonCmMask | cmMask)
            || conf.cmoutmask == edgeTrimMask;
        if (!supportedOutput
            || (!conf.chapter && conf.trimavsPath.empty())) {
            THROW(ArgumentException, "--mpeg2-partialにはCM解析を伴うカット出力が必要です");
        }
        if (!conf.filterScriptPath.empty() || !conf.postFilterScriptPath.empty()
            || !conf.noDelogo || !conf.eraseLogoPath.empty()) {
            THROW(ArgumentException, "--mpeg2-partialではフィルタ、ロゴ消しを使用できません");
        }
        if (conf.twoPass || conf.encoderParallel != 1
            || conf.encoderOptions.find(_T("--parallel")) != tstring::npos
            || conf.encoderOptions.find(_T("--zones")) != tstring::npos) {
            THROW(ArgumentException, "--mpeg2-partialでは2pass、分割並列、zonesを使用できません");
        }
        if (!conf.preEncBatchFile.empty()) {
            THROW(ArgumentException, "--mpeg2-partialではエンコード前バッチを使用できません");
        }
        if (conf.useMKVWhenSubExist) {
            THROW(ArgumentException, "--mpeg2-partialでは字幕存在時のMKV切替を使用できません");
        }
    }

    // muxerのデフォルト値
    if (conf.muxerPath.size() == 0) {
        if (conf.format == FORMAT_MP4) {
            conf.muxerPath = _T("muxer") + exeAppendix;
        } else if (conf.format == FORMAT_MKV) {
            conf.muxerPath = _T("mkvmerge") + exeAppendix;
        } else if (conf.format == FORMAT_TSREPLACE) {
            conf.muxerPath = _T("tsreplace") + exeAppendix;
        } else {
            conf.muxerPath = _T("tsmuxer") + exeAppendix;
        }
    }

    if (conf.mode == _T("ts") || conf.mode == _T("g")) {
        if (conf.srcFilePath.size() == 0) {
            THROWF(ArgumentException, "入力ファイルを指定してください");
        }
        if (conf.outVideoPath.size() == 0) {
            THROWF(ArgumentException, "出力ファイルを指定してください");
        }
    }

    if (tsAnalyzeOnly || conf.mode == _T("drcs") || conf.mode == _T("cm") || starts_with(conf.mode, _T("probe_"))) {
        if (conf.srcFilePath.size() == 0) {
            THROWF(ArgumentException, "入力ファイルを指定してください");
        }
    }

    if (!tsAnalyzeOnly && conf.chapter && !conf.ignoreNoLogo && (!conf.noLogoInCM || !conf.noDelogo)) {
        if (conf.logoPath.size() == 0) {
            THROW(ArgumentException, "ロゴが指定されていません");
        }
    }

    // CM解析は４つ揃える必要がある
    if (!tsAnalyzeOnly && (conf.chapterExePath.size() > 0 || conf.joinLogoScpPath.size() > 0)) {
        if (conf.chapterExePath.size() == 0) {
            THROW(ArgumentException, "chapter_exe.exeへのパスが設定されていません");
        }
        if (conf.joinLogoScpPath.size() == 0) {
            THROW(ArgumentException, "join_logo_scp.exeへのパスが設定されていません");
        }
    }

    if (conf.maxFadeLength < 0) {
        THROW(ArgumentException, "max-fade-lengthが不正");
    }
    if (conf.minOutputDuration < 0) {
        THROW(ArgumentException, "min-output-durationには0以上の値を指定してください");
    }
    if (conf.minOutputDuration == 0) {
        conf.minOutputDuration = 5;
    }

    if (conf.mode == _T("enctask")) {
        // 必要ない
        conf.workDir = _T("");
    }

    // exeを探す
    if (!tsAnalyzeOnly && conf.mode != _T("drcs") && !starts_with(conf.mode, _T("probe_"))) {
        auto search = [resolveExecutable](const tstring& path) {
            return pathNormalize(resolveExecutable(path));
        };
        conf.chapterExePath = search(conf.chapterExePath);
        conf.encoderPath = search(conf.encoderPath);
        if (conf.encoderFilterPath.size() > 0) {
            conf.encoderFilterPath = search(conf.encoderFilterPath);
        }
        conf.joinLogoScpPath = search(conf.joinLogoScpPath);
        if (!conf.nicoConvAssPath.empty()) {
            conf.nicoConvAssPath = search(conf.nicoConvAssPath);
        }
        if (!conf.nicoJKAssPath.empty()) {
            const auto script = search(conf.nicoJKAssPath);
            conf.nicoJKAssPath = pathNormalize(GetFullPathFrom(script.c_str(),
                File::exists(script) ? nullptr : GetModuleDirectory().c_str()));
        }
        // ch_sid.txt は実際に使用する変換ツールと同じディレクトリに配置
        // (nicojk_ass は exe_files 直下にあるが、.py を開発用に指定したときの場所にも対応して1つ上も探す)
        // 両方を指定したときは、通常の取得に使うNicoConvASSのものを読む
        const auto& nicoJKToolPath = !conf.nicoJKAssPath.empty() && !conf.nicoConvAssSpecified
            ? conf.nicoJKAssPath : conf.nicoConvAssPath;
        const auto toolDir = pathGetDirectory(pathNormalize(GetFullPathFrom(nicoJKToolPath.c_str())));
        conf.nicoConvChSidPath = toolDir + _T("/ch_sid.txt");
        if (!File::exists(conf.nicoConvChSidPath) && File::exists(toolDir + _T("/../ch_sid.txt"))) {
            conf.nicoConvChSidPath = pathNormalize(toolDir + _T("/../ch_sid.txt"));
        }
        conf.mp4boxPath = search(conf.mp4boxPath);
        conf.mkvmergePath = search(conf.mkvmergePath);
        conf.muxerPath = search(conf.muxerPath);
        conf.timelineditorPath = search(conf.timelineditorPath);
        // x262のTS (replace)出力は、raw MPEG-2 ESにmkvmergeで時刻情報を付けてから
        // matroskaとしてtsreplaceへ渡す(makeMuxerArgs)。ただしカット境界再エンコードは
        // timestamp付きMPEG-TSを直接tsreplaceへ渡すのでmkvmergeを一切使わない。
        // フル再エンコードへのフォールバックも廃止したため、カット境界再エンコード有効時は
        // 必ずこの経路になる。
        if (conf.encoder == ENCODER_X262 && conf.format == FORMAT_TSREPLACE
            && !conf.mpeg2Partial && !File::exists(conf.mkvmergePath)) {
            THROW(ArgumentException, "x262のTS (replace)出力にはmkvmergeパスが必要です");
        }
    }

    if (conf.srcFilePathOrg.size() == 0) {
        conf.srcFilePathOrg = conf.srcFilePath;
    }

    validateAnalysisCachePathConflict(conf.analysisCachePath, conf.resumeDir);

    if (!conf.analysisCachePath.empty()
        && (rgy_path_is_same(conf.analysisCachePath, conf.srcFilePath)
            || rgy_path_is_same(conf.analysisCachePath, conf.srcFilePathOrg))) {
        THROW(ArgumentException, "解析キャッシュの出力先に入力TSは指定できません");
    }

    return std::unique_ptr<ConfigWrapper>(new ConfigWrapper(ctx, conf));
}

// ネイティブ単体テスト用: parseArgsの結果を「キー=値」の改行区切りテキストにして返す。
// 明示値と固定の既定値に加え、実況ツールとチャンネル表の解決済みパスを出す。
// 作業ディレクトリはgetTmpDirが一時ディレクトリの作成を要するため含めない。
// 成功時0、Amatsukaze例外 (引数の拒否。数値や種別の不正を含む) 時1、想定外の例外時2、
// 引数不正時-1、出力バッファ不足時-2 (outputLengthに終端を除く必要文字数) を返す。
static int parseCommandLineForTest(int argc, const tchar* const* argv,
    tchar* output, size_t outputCapacity, size_t* outputLength, ResolveCliExecutable resolveExecutable) {
    constexpr int RESULT_REJECTED = 1;
    constexpr int RESULT_OTHER_EXCEPTION = 2;
    constexpr int RESULT_INVALID = -1;
    constexpr int RESULT_BUFFER_TOO_SMALL = -2;
    if (argv == nullptr || argc < 1 || outputLength == nullptr) return RESULT_INVALID;
    *outputLength = 0;
    try {
        AMTContext ctx;
        const auto setting = parseArgs(ctx, argc, const_cast<const tchar**>(argv), resolveExecutable);
        tstring text;
        auto add = [&](const tchar* key, const tstring& value) { text += tstring(key) + _T("=") + value + _T("\n"); };
        auto addInt = [&](const tchar* key, long long value) { add(key, StringFormat(_T("%lld"), value)); };
        auto join = [](const std::vector<tstring>& list) {
            tstring joined;
            for (const auto& item : list) joined += (joined.empty() ? _T("") : _T("|")) + item;
            return joined;
        };
        add(_T("mode"), setting->getMode());
        add(_T("mode_args"), setting->getModeArgs());
        add(_T("src"), setting->getSrcFilePath());
        add(_T("src_original"), setting->getSrcFileOriginalPath());
        add(_T("out_base"), setting->getOutFileBaseWithoutPrefix());
        add(_T("json"), setting->getOutInfoJsonPath());
        add(_T("filter"), setting->getFilterScriptPath());
        add(_T("post_filter"), setting->getPostFilterScriptPath());
        addInt(_T("encoder"), setting->getEncoder());
        add(_T("encoder_path"), setting->getEncoderPath());
        add(_T("encoder_options"), setting->getEncoderOptions());
        addInt(_T("encoder_filter"), setting->getEncoderFilter());
        add(_T("muxer_path"), setting->getMuxerPath());
        add(_T("timelineeditor_path"), setting->getTimelineEditorPath());
        add(_T("mp4box_path"), setting->getMp4BoxPath());
        add(_T("mkvmerge_path"), setting->getMkvMergePath());
        addInt(_T("format"), setting->getFormat());
        addInt(_T("service_id"), setting->getServiceId());
        addInt(_T("dump"), setting->isDumpStreamInfo());
        addInt(_T("no_remove_tmp"), setting->isNoRemoveTmp());
        addInt(_T("chapter"), setting->isChapterEnabled());
        addInt(_T("subtitles"), setting->isSubtitlesEnabled());
        addInt(_T("two_pass"), setting->isTwoPass());
        addInt(_T("audio_format_change"), setting->getAudioFormatChangeMode());
        addInt(_T("ignore_video_display_changes"), setting->isIgnoreVideoDisplayChanges());
        addInt(_T("enc_parallel"), setting->getEncoderParallel());
        addInt(_T("min_output_duration"), setting->getMinOutputDuration());
        addInt(_T("cm_cut_offset_frames"), setting->getCmCutOffsetFrames());
        addInt(_T("audio_bitrate"), setting->getAudioBitrateInKbps());
        addInt(_T("max_frames"), setting->getMaxFrames());
        addInt(_T("nicojk_mask"), setting->getNicoJKMask());
        const auto& source = setting->getNicoJKSource();
        add(_T("nicojk_file"), source.file);
        add(_T("nicojk_ass_path"), setting->getNicoJKAssPath());
        add(_T("nicojk_ch_sid_path"), setting->getNicoConvChSidPath());
        add(_T("nicojk_ref"), source.ref);
        add(_T("nicojk_ref_mode"), source.refMode.empty() ? _T("merge") : source.refMode);
        add(_T("nicojk_ref_sid"), source.refSid ? StringFormat(_T("%d"), *source.refSid) : _T(""));
        add(_T("nicojk_alt"), source.alt);
        add(_T("nicojk_program_title"), source.programTitle);
        add(_T("nicojk_dump_dir"), source.dumpDir);
        add(_T("nicojk_channel"), source.channel ? StringFormat(_T("%d"), *source.channel) : _T(""));
        add(_T("nicojk_start"), source.start ? StringFormat(_T("%.6f"), *source.start) : _T(""));
        add(_T("nicojk_program_start"), source.programStart ? StringFormat(_T("%.6f"), *source.programStart) : _T(""));
        add(_T("nicojk_offset"), source.offset ? StringFormat(_T("%.6f"), *source.offset) : _T(""));
        addInt(_T("print_prefix"), setting->getPrintPrefix());
        addInt(_T("sar_x"), setting->getUserSAR().first);
        addInt(_T("sar_y"), setting->getUserSAR().second);
        add(_T("logo"), join(setting->getLogoPath()));
        add(_T("erase_logo"), join(setting->getEraseLogoPath()));
        add(_T("resume_dir"), setting->getResumeDir());
        add(_T("analysis_cache"), setting->getAnalysisCachePath());
        addInt(_T("output_chapter_exe"), setting->isOutputChapterExeEnabled());
        add(_T("chapter_exe_output0"), setting->getChapterExeOutputPath(0));
        add(_T("chapter_exe_output1"), setting->getChapterExeOutputPath(1));
        *outputLength = text.size();
        if (output == nullptr || outputCapacity < text.size() + 1) return RESULT_BUFFER_TOO_SMALL;
        std::copy(text.begin(), text.end(), output);
        output[text.size()] = 0;
        return 0;
    } catch (const Exception&) {
        return RESULT_REJECTED;
    } catch (const std::exception&) {
        return RESULT_OTHER_EXCEPTION;
    }
}

extern "C" AMATSUKAZE_API int ParseCommandLineForTest(int argc, const tchar* const* argv,
    tchar* output, size_t outputCapacity, size_t* outputLength) {
    // 引数の値や既定値の試験では、ホストのPATHから実行ファイルを探索しない。
    return parseCommandLineForTest(argc, argv, output, outputCapacity, outputLength,
        [](const tstring& path) { return path; });
}

extern "C" AMATSUKAZE_API int ParseCommandLineWithExecutableSearchForTest(int argc, const tchar* const* argv,
    tchar* output, size_t outputCapacity, size_t* outputLength) {
    return parseCommandLineForTest(argc, argv, output, outputCapacity, outputLength, SearchExe);
}

extern "C" AMATSUKAZE_API int ReadNicoJKScriptLogFlagForTest(int argc, const tchar* argv[]) {
    try {
        AMTContext ctx;
        const auto setting = parseArgs(ctx, argc, argv, [](const tstring& path) { return path; });
        NicoJK nicojk(ctx, *setting);
        constexpr int serviceId = 23608;
        constexpr time_t startTime = 1700000000;
        constexpr int duration = 60;
        const auto args = nicojk.MakeNicoJKScriptArgs(_T(""), serviceId, startTime, duration);
        return (args + _T(" ")).find(_T(" --prefer-nicojk-log ")) != tstring::npos ? 1 : 0;
    } catch (const Exception&) {
        return -1;
    } catch (const std::exception&) {
        return -1;
    }
}

static std::mutex g_log_mutex;
static void amatsukaze_av_log_callback(
    void* ptr, int level, const char* fmt, va_list vl) {
    level &= 0xff;

    if (level > av_log_get_level()) {
        return;
    }

    char buf[1024];
    vsnprintf(buf, sizeof(buf), fmt, vl);
    int len = (int)strlen(buf);
    if (len == 0) {
        return;
    }

    static const char* log_levels[] = {
        "panic", "fatal", "error", "warn", "info", "verb", "debug", "trace"
    };

    std::lock_guard<std::mutex> lock(g_log_mutex);

    static bool print_prefix = true;
    bool tmp_pp = print_prefix;
    print_prefix = (buf[len - 1] == '\r' || buf[len - 1] == '\n');
    if (tmp_pp) {
        int logtype = level / 8;
        const char* level_str =
            (logtype >= (int)(sizeof(log_levels) / sizeof(log_levels[0])))
            ? "unk" : log_levels[logtype];
        fprintf(stderr, "FFMPEG [%s] %s", level_str, buf);
    } else {
        fprintf(stderr, "%s",buf);
    }
    if (print_prefix) {
        fflush(stderr);
    }
}

int NicoJKWavMain(AMTContext& ctx, const ConfigWrapper& setting);

static int amatsukazeTranscodeMain(AMTContext& ctx, const ConfigWrapper& setting) {
    try {

        if (!setting.isTsAnalyzeOnly() && setting.isSubtitlesEnabled()) {
            // DRCSマッピングをロード
            ctx.loadDRCSMapping(setting.getDRCSMapPath());
        }

        tstring mode = setting.getMode();
        if (mode == _T("ts") || setting.isAnalysisOnly())
            transcodeMain(ctx, setting);
        else if (mode == _T("g"))
            transcodeSimpleMain(ctx, setting);
        else if (mode == _T("drcs"))
            searchDrcsMain(ctx, setting);
        else if (mode == _T("probe_subtitles"))
            detectSubtitleMain(ctx, setting);
        else if (mode == _T("probe_audio"))
            detectAudioMain(ctx, setting);

        else if (mode == _T("nicojk_wav"))
            return NicoJKWavMain(ctx, setting);
        else if (mode == _T("test_print_crc"))
            return test::PrintCRCTable(ctx, setting);
        else if (mode == _T("test_crc"))
            return test::CheckCRC(ctx, setting);
        else if (mode == _T("test_read_bits"))
            return test::ReadBits(ctx, setting);
        else if (mode == _T("test_auto_buffer"))
            return test::CheckAutoBuffer(ctx, setting);
        else if (mode == _T("test_caption_text_length"))
            return test::CaptionTextLength(ctx, setting);
        else if (mode == _T("test_verifympeg2ps"))
            return test::VerifyMpeg2Ps(ctx, setting);
        else if (mode == _T("test_readts"))
            return test::ReadTS(ctx, setting);
        else if (mode == _T("test_aacdec"))
            return test::AacDecode(ctx, setting);
        else if (mode == _T("test_wavewrite"))
            return test::WaveWriteHeader(ctx, setting);
        else if (mode == _T("test_process"))
            return test::ProcessTest(ctx, setting);
        else if (mode == _T("test_streamreform"))
            return test::FileStreamInfo(ctx, setting);
        else if (mode == _T("test_parseargs"))
            return test::ParseArgs(ctx, setting);
        else if (mode == _T("test_logoframe"))
            return test::LogoFrameTest(ctx, setting);
        else if (mode == _T("test_dualmono"))
            return test::SplitDualMonoAAC(ctx, setting);
        else if (mode == _T("test_aacdecode"))
            return test::AACDecodeTest(ctx, setting);
        else if (mode == _T("test_ass"))
            return test::CaptionASS(ctx, setting);
        else if (mode == _T("test_eo"))
            return test::EncoderOptionParse(ctx, setting);
        else if (mode == _T("test_perf"))
            return test::DecodePerformance(ctx, setting);
        else if (mode == _T("test_zone"))
            return test::BitrateZones(ctx, setting);
        else if (mode == _T("test_zone2"))
            return test::BitrateZonesBug(ctx, setting);
        else if (mode == _T("test_vfr_input"))
            return test::VFRInputDetection(ctx, setting);
        else if (mode == _T("test_printf"))
            return test::PrintfBug(ctx, setting);
        else if (mode == _T("test_resource"))
            return test::ResourceTest(ctx, setting);

        else {
            ctx.errorF(_T("--modeの指定が間違っています: %s\n"), mode.c_str());
            return 1;
        }

        return 0;
    } catch (const NoLogoException&) {
        // ロゴ無しは100とする。詳細は例外メッセージがログに出る。
        return 100;
    } catch (const NoDrcsMapException&) {
        // DRCSマッピングなしは101とする
        return 101;
    } catch (const AvisynthError& avserror) {
        ctx.error(_T("AviSynth Error"));
        ctx.error(char_to_tstring(avserror.msg));
        return 2;
    } catch (const Exception&) {
        return 1;
    } catch (const std::bad_alloc&) {
        ctx.error(_T("メモリの確保に失敗しました"));
        return 1;
    } catch (const std::exception& e) {
        ctx.errorF(_T("標準例外: %s"), char_to_tstring(e.what()).c_str());
        return 1;
    }
}

int RunAmatsukazeCLI(int argc, const tchar* argv[]) {
    try {
        printCopyright();

        AMTContext ctx;

        ctx.setDefaultCP();

        auto setting = parseArgs(ctx, argc, argv);

        ctx.setTimePrefix(setting->getPrintPrefix() == AMT_PREFIX_TIME);

        // CPUアフィニティを設定
        if (!SetCPUAffinity(setting->getAffinityGroup(), setting->getAffinityMask())) {
            ctx.error(_T("CPUアフィニティを設定できませんでした"));
        }

        // FFMPEGライブラリ初期化
        av_log_set_callback(amatsukaze_av_log_callback);
        //av_register_all();

        // キャプションDLL初期化
        InitializeCPW();

        return amatsukazeTranscodeMain(ctx, *setting);
    } catch (const Exception&) {
        // parseArgsでエラー
        printHelp(argv[0]);
        return 1;
    }
}
