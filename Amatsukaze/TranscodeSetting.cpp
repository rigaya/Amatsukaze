/**
* Amtasukaze Avisynth Source Plugin
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/

#include "TranscodeSetting.h"
#include "EncoderOptionParser.h"
#include <algorithm>
#include <cmath>

// カラースペース定義を使うため
#include "libavutil/pixfmt.h"

BitrateZone::BitrateZone() :
    EncoderZone(),
    bitrate(0.0),
    qualityOffset(0.0),
    startSec(BITRATE_ZONE_SEC_UNSET),
    endSec(BITRATE_ZONE_SEC_UNSET) {}
BitrateZone::BitrateZone(EncoderZone zone) :
    EncoderZone(zone),
    bitrate(0.0),
    qualityOffset(0.0),
    startSec(BITRATE_ZONE_SEC_UNSET),
    endSec(BITRATE_ZONE_SEC_UNSET) {}
BitrateZone::BitrateZone(EncoderZone zone, double bitrate, double qualityOffset) :
    EncoderZone(zone),
    bitrate(bitrate),
    qualityOffset(qualityOffset),
    startSec(BITRATE_ZONE_SEC_UNSET),
    endSec(BITRATE_ZONE_SEC_UNSET) {}

bool BitrateZone::hasTimeRange() const {
    return startSec >= 0.0 && endSec >= 0.0;
}

// カラースペース3セット
// FFmpegの列挙値を各エンコーダが受理する文字列へ変換する

// HWエンコーダ(QSVEnc/NVEnc/VCEEnc)に指定するタイムベース
// 24000/1001, 30000/1001, 60000/1001, 120000/1001, 25, 30 のいずれのフレーム間隔も
// 整数tickで表現できるため、VFR時にタイムスタンプの丸め誤差が発生しない
static const int HWENC_TIMEBASE_NUM = 1;
static const int HWENC_TIMEBASE_DEN = 120000;

static bool isHWEncoder(ENUM_ENCODER encoder) {
    return encoder == ENCODER_QSVENC || encoder == ENCODER_NVENC || encoder == ENCODER_VCEENC;
}

// 3原色
/* static */ const char* av::getColorPrimStr(int color_prim, ENUM_ENCODER encoder) {
    switch (color_prim) {
    case AVCOL_PRI_BT709: return "bt709";
    case AVCOL_PRI_BT470M: return "bt470m";
    case AVCOL_PRI_BT470BG: return "bt470bg";
    case AVCOL_PRI_SMPTE170M: return (encoder == ENCODER_SVTAV1) ? "bt601" : "smpte170m";
    case AVCOL_PRI_SMPTE240M: return (encoder == ENCODER_SVTAV1) ? "smpte240" : "smpte240m";
    case AVCOL_PRI_FILM: return "film";
    case AVCOL_PRI_BT2020: return "bt2020";
    case AVCOL_PRI_SMPTE428:
        return (encoder == ENCODER_SVTAV1) ? "xyz" : (isHWEncoder(encoder) ? "st428" : "smpte428");
    case AVCOL_PRI_SMPTE431:
        return (encoder == ENCODER_SVTAV1) ? "smpte431" : (isHWEncoder(encoder) ? "st431-2" : "smpte431");
    case AVCOL_PRI_SMPTE432:
        return (encoder == ENCODER_SVTAV1) ? "smpte432" : (isHWEncoder(encoder) ? "st432-1" : "smpte432");
    case AVCOL_PRI_JEDEC_P22:
        if (encoder == ENCODER_SVTAV1) return "ebu3213";
        if (isHWEncoder(encoder)) return "ebu3213-e";
        break;
    default:
        break;
    }
    THROWF(FormatException, "Unsupported color primaries (%d)", color_prim);
    return NULL;
}

// ガンマ
/* static */ const char* av::getTransferCharacteristicsStr(int transfer_characteritics, ENUM_ENCODER encoder) {
    switch (transfer_characteritics) {
    case AVCOL_TRC_BT709: return "bt709";
    case AVCOL_TRC_GAMMA22: return "bt470m";
    case AVCOL_TRC_GAMMA28: return "bt470bg";
    case AVCOL_TRC_SMPTE170M: return (encoder == ENCODER_SVTAV1) ? "bt601" : "smpte170m";
    case AVCOL_TRC_SMPTE240M: return (encoder == ENCODER_SVTAV1) ? "smpte240" : "smpte240m";
    case AVCOL_TRC_LINEAR: return "linear";
    case AVCOL_TRC_LOG: return "log100";
    case AVCOL_TRC_LOG_SQRT: return (encoder == ENCODER_SVTAV1) ? "log100-sqrt10" : "log316";
    case AVCOL_TRC_IEC61966_2_4: return (encoder == ENCODER_SVTAV1) ? "iec61966" : "iec61966-2-4";
    case AVCOL_TRC_BT1361_ECG: return (encoder == ENCODER_SVTAV1) ? "bt1361" : "bt1361e";
    case AVCOL_TRC_IEC61966_2_1: return (encoder == ENCODER_SVTAV1) ? "srgb" : "iec61966-2-1";
    case AVCOL_TRC_BT2020_10: return "bt2020-10";
    case AVCOL_TRC_BT2020_12: return "bt2020-12";
    case AVCOL_TRC_SMPTE2084: return "smpte2084";
    case AVCOL_TRC_SMPTE428: return "smpte428";
    case AVCOL_TRC_ARIB_STD_B67: return (encoder == ENCODER_SVTAV1) ? "hlg" : "arib-std-b67";
    default:
        break;
    }
    THROWF(FormatException, "Unsupported color transfer characteristics (%d)", transfer_characteritics);
    return NULL;
}

// 変換係数
/* static */ const char* av::getColorSpaceStr(int color_space, ENUM_ENCODER encoder) {
    switch (color_space) {
    case AVCOL_SPC_RGB: return (encoder == ENCODER_X265) ? "gbr" : (encoder == ENCODER_SVTAV1 ? "identity" : "GBR");
    case AVCOL_SPC_BT709: return "bt709";
    case AVCOL_SPC_FCC: return "fcc";
    case AVCOL_SPC_BT470BG: return "bt470bg";
    case AVCOL_SPC_SMPTE170M: return (encoder == ENCODER_SVTAV1) ? "bt601" : "smpte170m";
    case AVCOL_SPC_SMPTE240M: return (encoder == ENCODER_SVTAV1) ? "smpte240" : "smpte240m";
    case AVCOL_SPC_YCGCO: return (encoder == ENCODER_X265 || encoder == ENCODER_SVTAV1) ? "ycgco" : "YCgCo";
    case AVCOL_SPC_BT2020_NCL: return (encoder == ENCODER_SVTAV1) ? "bt2020-ncl" : "bt2020nc";
    case AVCOL_SPC_BT2020_CL: return (encoder == ENCODER_SVTAV1) ? "bt2020-cl" : "bt2020c";
    case AVCOL_SPC_SMPTE2085: return "smpte2085";
    case AVCOL_SPC_CHROMA_DERIVED_NCL:
        return (encoder == ENCODER_SVTAV1) ? "chroma-ncl" : (isHWEncoder(encoder) ? "derived-ncl" : "chroma-derived-nc");
    case AVCOL_SPC_CHROMA_DERIVED_CL:
        return (encoder == ENCODER_SVTAV1) ? "chroma-cl" : (isHWEncoder(encoder) ? "derived-cl" : "chroma-derived-c");
    case AVCOL_SPC_ICTCP: return isHWEncoder(encoder) ? "ictco" : (encoder == ENCODER_X264 ? "ICtCp" : "ictcp");
    default:
        break;
    }
    THROWF(FormatException, "Unsupported color space (%d)", color_space);
    return NULL;
}

double BitrateSetting::getTargetBitrate(VIDEO_STREAM_FORMAT format, double srcBitrate) const {
    double base = a * srcBitrate + b;
    if (format == VS_H264) {
        return base * h264;
    } else if (format == VS_H265) {
        return base * h265;
    }
    return base;
}

/* static */ const tchar* encoderToString(ENUM_ENCODER encoder) {
    switch (encoder) {
    case ENCODER_X264: return _T("x264");
    case ENCODER_X265: return _T("x265");
    case ENCODER_QSVENC: return _T("QSVEnc");
    case ENCODER_NVENC: return _T("NVEnc");
    case ENCODER_VCEENC: return _T("VCEEnc");
    case ENCODER_SVTAV1: return _T("SVT-AV1");
    case ENCODER_X262: return _T("x262");
    case ENCODER_INVALID: break;
    }
    return _T("Unknown");
}

/* static */ bool encoderOutputInContainer(const ENUM_ENCODER encoder, const ENUM_FORMAT format) {
    switch (encoder) {
    case ENCODER_QSVENC:
    case ENCODER_NVENC:
    case ENCODER_VCEENC:
        return (format == FORMAT_MP4 || format == FORMAT_MKV || format == FORMAT_TSREPLACE);
    default:
        break;
    }
    return false;
}

/* static */ tstring makeEncoderArgs(
    ENUM_ENCODER encoder,
    const tstring& binpath,
    const tstring& options,
    const VideoFormat& fmt,
    const tstring& timecodepath,
    int vfrTimingFps,
    const ENUM_FORMAT format,
    const tstring& outpath,
    bool sarInContainerOnly) {
    StringBuilderT sb;

    sb.append(_T("\"%s\""), binpath);

    // y4mヘッダにあるので必要ない
    //ss << " --fps " << fmt.frameRateNum << "/" << fmt.frameRateDenom;
    //ss << " --input-res " << fmt.width << "x" << fmt.height;
    //ss << " --sar " << fmt.sarWidth << ":" << fmt.sarHeight;

    // x262(MPEG-2)だけは例外で、SARをsequence headerの
    // aspect_ratio_information(Table 6-3 = DARコード)として解釈する。
    // そのためy4mヘッダの実SARをそのまま使わせると表示アスペクトが狂う
    // (例: 1440x1080 SAR 4:3 → aspect_ratio_information=2 = DAR 4:3。正しくは16:9)。
    // CLIの--sarはy4mヘッダより優先されるので、ここでDARを明示して上書きする。
    // sarInContainerOnly時はエンコーダにSARを渡さない方針なので何もしない。
    if (encoder == ENCODER_X262 && !sarInContainerOnly && !fmt.isSARUnspecified()) {
        int darWidth = 0, darHeight = 0;
        fmt.getDAR(darWidth, darHeight);
        if (darWidth > 0 && darHeight > 0) {
            sb.append(_T(" --sar %d:%d"), darWidth, darHeight);
        }
    }

    if (encoder == ENCODER_SVTAV1) {
        if (fmt.colorPrimaries != AVCOL_PRI_UNSPECIFIED) {
            sb.append(_T(" --color-primaries %s"), av::getColorPrimStr(fmt.colorPrimaries, encoder));
        }
        if (fmt.transferCharacteristics != AVCOL_TRC_UNSPECIFIED) {
            sb.append(_T(" --transfer-characteristics %s"), av::getTransferCharacteristicsStr(fmt.transferCharacteristics, encoder));
        }
        if (fmt.colorSpace != AVCOL_SPC_UNSPECIFIED) {
            sb.append(_T(" --matrix-coefficients %s"), av::getColorSpaceStr(fmt.colorSpace, encoder));
        }
    } else {
        if (fmt.colorPrimaries != AVCOL_PRI_UNSPECIFIED) {
            sb.append(_T(" --colorprim %s"), av::getColorPrimStr(fmt.colorPrimaries, encoder));
        }
        if (fmt.transferCharacteristics != AVCOL_TRC_UNSPECIFIED) {
            sb.append(_T(" --transfer %s"), av::getTransferCharacteristicsStr(fmt.transferCharacteristics, encoder));
        }
        if (fmt.colorSpace != AVCOL_SPC_UNSPECIFIED) {
            sb.append(_T(" --colormatrix %s"), av::getColorSpaceStr(fmt.colorSpace, encoder));
        }
    }

    // インターレース
    switch (encoder) {
    case ENCODER_X264:
    case ENCODER_X262:
    case ENCODER_QSVENC:
    case ENCODER_NVENC:
    case ENCODER_VCEENC:
        sb.append(fmt.progressive ? _T("") : _T(" --tff"));
        break;
    case ENCODER_X265:
        //sb.append(fmt.progressive ? " --no-interlace" : " --interlace tff");
        if (fmt.progressive == false) {
            THROW(ArgumentException, "HEVCのインターレース出力には対応していません");
        }
        break;
    case ENCODER_SVTAV1:
        if (fmt.progressive == false) {
            THROW(ArgumentException, "AV1のインターレース出力には対応していません");
        }
        break;
    case ENCODER_INVALID: break;
    }

    // タイムベースを明示指定する
    // 指定しない場合は入力フレームレートから自動決定されるが、
    // 分母が半端な値になるとVFRのタイムスタンプに丸め誤差が乗るため固定する
    // optionsより前に置いているので、ユーザが明示指定した場合はそちらが優先される
    if (isHWEncoder(encoder)) {
        sb.append(_T(" --timebase %d/%d"), HWENC_TIMEBASE_NUM, HWENC_TIMEBASE_DEN);
    }

    if (encoder == ENCODER_SVTAV1) {
        sb.append(_T(" %s -b \"%s\" --progress 2"), options, outpath);
    } else {
        sb.append(_T(" %s -o \"%s\""), options, outpath);
    }

    // 入力形式
    switch (encoder) {
    case ENCODER_X264:
        sb.append(_T(" --stitchable"))
            .append(_T(" --demuxer y4m -"));
        break;
    case ENCODER_X262:
        sb.append(_T(" --mpeg2 --stitchable"))
            .append(_T(" --demuxer y4m -"));
        break;
    case ENCODER_X265:
        sb.append(_T(" --no-opt-qp-pps --no-opt-ref-list-length-pps"))
            .append(_T(" --y4m --input -"));
        break;
    case ENCODER_QSVENC:
    case ENCODER_NVENC:
    case ENCODER_VCEENC:
        if (encoderOutputInContainer(encoder, format)) {
            if (format == FORMAT_MKV) {
                sb.append(_T(" --output-format matroska"));
            } else if (format == FORMAT_MP4 || format == FORMAT_TSREPLACE) {
                sb.append(_T(" --output-format mp4"));
            }
        }
        sb.append(_T(" --y4m -i -"));
        break;
    case ENCODER_SVTAV1:
        sb.append(_T(" -i stdin"));
        break;
    case ENCODER_INVALID: break;
    }

    if (timecodepath.size() > 0
        && (encoder == ENCODER_X264
            || encoder == ENCODER_X262
            || encoder == ENCODER_QSVENC
            || encoder == ENCODER_NVENC
            || encoder == ENCODER_VCEENC)) {
        std::pair<int, int> timebase = std::make_pair(fmt.frameRateNum * (vfrTimingFps / 30), fmt.frameRateDenom);
        sb.append(_T(" --tcfile-in \"%s\" --timebase %d/%d"), timecodepath, timebase.second, timebase.first);
    }

    return sb.str();
}

/* static */ tstring makeEncoderFilterArgs(
    const tstring& binpath,
    const tstring& options,
    const VideoFormat& fmt,
    const tstring& inputTimecodePath,
    const tstring& outputTimecodePath,
    ENUM_ENCODER outputEncoder) {
    StringBuilderT sb;

    sb.append(_T("\"%s\" --y4m -i -"), binpath);
    if (!fmt.progressive) {
        // y4mのインタレースフラグが認識されないため明示する
        sb.append(_T(" --interlace tff"));
    }
    // タイムベースを明示指定する (理由はmakeEncoderArgsのコメント参照)
    // エンコーダフィルタは常にHWエンコーダなので無条件に付加する
    sb.append(_T(" --timebase %d/%d"), HWENC_TIMEBASE_NUM, HWENC_TIMEBASE_DEN);
    if (!inputTimecodePath.empty()) {
        // AVSフィルタ由来のVFRタイムコードを入力フレームの時刻として与える。
        // Amatsukazeはy4mをヘッダFPSのCFRとして書き出すため、時刻を伝える手段はこれしかない。
        // フィルタがフレーム数を変えても、出力タイムコードは入力の時間軸上に得られる。
        sb.append(_T(" --tcfile-in \"%s\""), inputTimecodePath);
    }
    if (!options.empty()) {
        sb.append(_T(" %s"), options);
    }
    // HWEncのraw codec出力は、出力形式をrawと明示しない限り内蔵Y4M writerを使用する。
    sb.append(_T(" -c raw"));
    if (isHWEncoder(outputEncoder)) {
        // HWEnc同士ではFRAME行のXts/Xdur拡張を読み取れるため、VFRの表示時刻を次段へ伝える。
        // x264/x265/SVT-AV1はこの独自拡張に対応しないので付加しない。
        sb.append(_T(" --y4m-timestamp"));
    }
    sb.append(_T(" -o -"));
    if (!outputTimecodePath.empty()) {
        sb.append(_T(" --timecode \"%s\""), outputTimecodePath);
    }
    // 進捗表示と結果サマリだけ抑制し、
    // フィルタが実際にどう適用されたか、どのGPUが選択されたかはログに残す
    sb.append(_T(" --log-level core_progress=error,core_result=error"));
    return sb.str();
}

/* static */ const tchar* audioEncoderToString(ENUM_AUDIO_ENCODER fmt) {
    switch (fmt) {
    case AUDIO_ENCODER_NONE: return _T("none");
    case AUDIO_ENCODER_NEROAAC: return _T("neroaac");
    case AUDIO_ENCODER_QAAC: return _T("qaac");
    case AUDIO_ENCODER_FDKAAC: return _T("fdkaac");
    case AUDIO_ENCODER_OPUSENC: return _T("opus");
    case AUDIO_ENCODER_INVALID: break;
    }
    return _T("unknown");
}

/* static */ tstring makeAudioEncoderArgs(
    ENUM_AUDIO_ENCODER encoder,
    const tstring& binpath,
    const tstring& options,
    int kbps,
    const tstring& outpath) {
    StringBuilderT sb;

    sb.append(_T("\"%s\" %s"), binpath, options);

    if (kbps) {
        switch (encoder) {
        case AUDIO_ENCODER_NEROAAC:
            sb.append(_T(" -br %d "), kbps * 1000);
            break;
        case AUDIO_ENCODER_QAAC:
            sb.append(_T(" -a %d "), kbps * 1000);
            break;
        case AUDIO_ENCODER_FDKAAC:
            sb.append(_T(" -b %d "), kbps * 1000);
            break;
        case AUDIO_ENCODER_OPUSENC:
            sb.append(_T(" --vbr --bitrate %d "), kbps);
            break;
        default:
            break;
        }
    }

    switch (encoder) {
    case AUDIO_ENCODER_NEROAAC:
        sb.append(_T(" -ignorelength -if - -of \"%s\""), outpath);
        break;
    case AUDIO_ENCODER_QAAC:
    case AUDIO_ENCODER_FDKAAC:
        sb.append(_T(" -o \"%s\" -"), outpath);
        break;
    case AUDIO_ENCODER_OPUSENC:
        sb.append(_T(" - \"%s\""), outpath);
        break;
    default:
        break;
    }

    return sb.str();
}

bool sarValid(const std::pair<int, int>& sar) {
    return sar.first > 0 && sar.second > 0;
}

// -itags 用にエスケープ（値内の " を \" に、% を %% に）
static tstring escapeItagsValue(const tstring& s) {
    tstring ret;
    ret.reserve(s.size() + 16);
    for (const auto c : s) {
        if (c == _T('"')) {
            ret += _T("\\\"");
        } else if (c == _T('%')) {
            ret += _T("%%");
        } else {
            ret += c;
        }
    }
    return ret;
}

// MKV global-tags XML用にエスケープ（<,>,&,".'）
static std::string escapeXmlAttr(const std::string& s) {
    std::string ret;
    ret.reserve(s.size() + 8);
    for (const unsigned char c : s) {
        switch (c) {
        case '<': ret += "&lt;"; break;
        case '>': ret += "&gt;"; break;
        case '&': ret += "&amp;"; break;
        case '"': ret += "&quot;"; break;
        case '\'': ret += "&apos;"; break;
        default: ret += (char)c; break;
        }
    }
    return ret;
}

// mp4にmuxされる字幕(tx3g)があるかどうか
// ASS/WebVTT/NicoJKはmp4には入れず別ファイルとして出力するため、対象はSRTのみ
static bool hasMp4Subtitles(const std::vector<tstring>& subsTitles) {
    return std::any_of(subsTitles.begin(), subsTitles.end(),
        [](const tstring& title) { return title == _T("SRT"); });
}

/* static */ std::vector<std::pair<tstring, bool>> makeMuxerArgs(
    const ENUM_ENCODER encoder,
    const std::pair<int, int>& userSAR,
    const ENUM_FORMAT format,
    const tstring& binpath,
    const tstring& mkvmergepath,
    const tstring& timelineeditorpath,
    const tstring& mp4boxpath,
    const tstring& srcTSFilePath,
    const tstring& inVideo,
    const bool encoderOutputInContainer,
    const bool tsreplaceMpegtsInput,
    const VideoFormat& videoFormat,
    const std::vector<tstring>& inAudios,
    const tstring& tmpdir,
    const tstring& outpath,
    const tstring& tmpout1path,
    const tstring& tmpout2path,
    const tstring& chapterpath,
    const tstring& timecodepath,
    std::pair<int, int> timebase,
    const std::vector<tstring>& inSubs,
    const std::vector<tstring>& subsTitles,
    const tstring& metapath,
    const bool tsreplaceRemoveTypeD,
    const int tsreplaceStartupPreroll,
    const tstring& tsreplaceCutList,
    bool muxerAddEncoderCmd,
    bool sarInContainerOnly,
    const tstring& encoderName,
    const tstring& encoderOptions,
    const std::vector<tstring>& audioTrackNames,
    const std::vector<tstring>& audioTrackLanguages) {
    if (!audioTrackNames.empty() && audioTrackNames.size() != inAudios.size()) {
        THROW(ArgumentException, "音声トラック名の数が音声ファイル数と一致しません");
    }
    if (!audioTrackLanguages.empty() && audioTrackLanguages.size() != inAudios.size()) {
        THROW(ArgumentException, "音声言語の数が音声ファイル数と一致しません");
    }
    std::vector<std::pair<tstring, bool>> ret;

    StringBuilderT sb;
    sb.append(_T("\"%s\""), binpath);

    if (format == FORMAT_MP4) {
        bool needChapter = (chapterpath.size() > 0);
        bool needSubs = (inSubs.size() > 0);
        const bool needTimecode = (timecodepath.size() > 0);
        // 字幕(tx3g)を入れる場合は -tight (サンプル単位インターリーブ) を指定する
        // mp4boxの既定は0.5秒単位のインターリーブだが、1サンプルが数秒ある字幕のような
        // 疎なトラックは「1周につき1サンプル」書き出されるため、映像より大幅に先行して
        // ファイル前方に偏る。この状態でシークすると、プレイヤーが字幕を取りに行くために
        // 数百MB単位の逆方向シークを繰り返し、字幕の更新が数秒〜数十秒止まる
        const bool tightInterleave = hasMp4Subtitles(subsTitles);

        sb.clear();
        sb.append(_T("\"%s\""), mp4boxpath);
        sb.append(_T(" -brand mp42 -ab mp41 -ab iso2"));
        // timecodeがない場合は、この呼び出しが字幕入りの最終出力を書く
        if (tightInterleave && !needTimecode) {
            sb.append(_T(" -tight"));
        }
        sb.append(_T(" -tmp \"%s\""), tmpdir);
        sb.append(_T(" -add \"%s#video:name=Video:forcesync"), inVideo);
        if (!encoderOutputInContainer) {
            if (videoFormat.fixedFrameRate) {
                sb.append(_T(":fps=%d/%d"), videoFormat.frameRateNum, videoFormat.frameRateDenom);
            }
        }
        // sarInContainerOnly のときはエンコーダ直出力(mp4)でもmp4box側でSAR上書き
        if ((!encoderOutputInContainer || sarInContainerOnly) && (encoder == ENCODER_SVTAV1 || sarInContainerOnly) && (!videoFormat.isSARUnspecified() || sarValid(userSAR))) {
            const int sarW = sarValid(userSAR) ? userSAR.first : videoFormat.sarWidth;
            const int sarH = sarValid(userSAR) ? userSAR.second : videoFormat.sarHeight;
            sb.append(_T(":par=%d:%d"), sarW, sarH);
        }
        sb.append(_T("\""));
        for (int i = 0; i < (int)inAudios.size(); i++) {
            // 名前に空白があっても分割されないよう、インポート指定全体を引用する。
            sb.append(_T(" -add \"%s#audio:name=%s"), inAudios[i],
                audioTrackNames.empty() || audioTrackNames[i].empty()
                    ? StringFormat(_T("Audio%d"), i) : audioTrackNames[i]);
            if (!audioTrackLanguages.empty() && !audioTrackLanguages[i].empty()) {
                sb.append(_T(":lang=%s"), audioTrackLanguages[i]);
            }
            sb.append(_T("\""));
        }
        if (needChapter && !needTimecode) {
            sb.append(_T(" -chap \"%s\""), chapterpath);
            needChapter = false;
        }
        if (needSubs && !needTimecode) {
            for (int i = 0; i < (int)inSubs.size(); i++) {
                if (subsTitles[i] == _T("SRT")) { // mp4はSRTのみ
                    sb.append(_T(" -add \"%s#:name=%s\""), inSubs[i], subsTitles[i]);
                }
            }
            needSubs = false;
        }
        tstring dst = (needTimecode || needChapter || needSubs) ? tmpout1path : outpath;
        if (muxerAddEncoderCmd && dst == outpath) {
            const tstring toolVal = tstring(_T("Amatsukaze ")) + encoderName + _T(" ") + encoderOptions;
            sb.append(_T(" -itags \"tool=%s\""), escapeItagsValue(toolVal).c_str());
        }
        sb.append(_T(" -new \"%s\""), dst);
        ret.push_back(std::make_pair(sb.str(), true));
        sb.clear();

        if (needTimecode) {
            const tstring timelineeditorout = (needChapter || needSubs) ? tmpout2path : outpath;
            // 必要ならtimelineeditorでtimecodeを埋め込む
            sb.append(_T("\"%s\""), timelineeditorpath)
                .append(_T(" --track 1"))
                .append(_T(" --timecode \"%s\""), timecodepath)
                .append(_T(" --media-timescale %d"), timebase.first)
                .append(_T(" --media-timebase %d"), timebase.second)
                .append(_T(" \"%s\""), dst)
                .append(_T(" \"%s\""), timelineeditorout);
            ret.push_back(std::make_pair(sb.str(), false));
            sb.clear();
            dst = timelineeditorout;
        }

        if (needChapter || needSubs) {
            // 字幕とチャプターを埋め込む
            sb.append(_T("\"%s\" -brand mp42 -ab mp41 -ab iso2"), mp4boxpath);
            // timecodeがある場合は、こちらが字幕入りの最終出力を書く
            if (tightInterleave) {
                sb.append(_T(" -tight"));
            }
            sb.append(_T(" -add \"%s\""), dst);
            sb.append(_T(" -tmp \"%s\""), tmpdir);
            for (int i = 0; i < (int)inSubs.size(); i++) {
                if (subsTitles[i] == _T("SRT")) { // mp4はSRTのみ
                    sb.append(_T(" -add \"%s#:name=%s\""), inSubs[i], subsTitles[i]);
                }
            }
            // timelineeditorがチャプターを消すのでtimecodeがある時はmp4boxで入れる
            // timecodeがある場合はこっちでチャプターを入れる
            if (needChapter) {
                sb.append(_T(" -chap \"%s\""), chapterpath);
            }
            if (muxerAddEncoderCmd) {
                const tstring toolVal = tstring(_T("Amatsukaze ")) + encoderName + _T(" ") + encoderOptions;
                sb.append(_T(" -itags \"tool=%s\""), escapeItagsValue(toolVal).c_str());
            }
            sb.append(_T(" -new \"%s\""), outpath);
            ret.push_back(std::make_pair(sb.str(), true));
            sb.clear();
        } else if (needTimecode && muxerAddEncoderCmd) {
            // チャプターも字幕もない場合は、タイムコード埋め込み後の出力にタグを付与する
            const tstring toolVal = tstring(_T("Amatsukaze ")) + encoderName + _T(" ") + encoderOptions;
            sb.append(_T("\"%s\" -tmp \"%s\" -itags \"tool=%s\" \"%s\""),
                mp4boxpath, tmpdir, escapeItagsValue(toolVal).c_str(), outpath);
            ret.push_back(std::make_pair(sb.str(), true));
            sb.clear();
        }
    } else if (format == FORMAT_MKV) {

        if (chapterpath.size() > 0) {
            sb.append(_T(" --chapters \"%s\""), chapterpath);
        }

        sb.append(_T(" -o \"%s\""), outpath);

        if (timecodepath.size()) {
            sb.append(_T(" --timestamps \"0:%s\""), timecodepath);
        } else if (!encoderOutputInContainer) {
            sb.append(_T(" --default-duration \"0:%d/%dfps\""), videoFormat.frameRateNum, videoFormat.frameRateDenom);
        }
        // sarInContainerOnly のときはエンコーダ直出力(mkv)でもmkvmerge側でSAR上書き
        if ((!encoderOutputInContainer || sarInContainerOnly) && (encoder == ENCODER_SVTAV1 || sarInContainerOnly) && (!videoFormat.isSARUnspecified() || sarValid(userSAR))) {
            const int sarW = sarValid(userSAR) ? userSAR.first : videoFormat.sarWidth;
            const int sarH = sarValid(userSAR) ? userSAR.second : videoFormat.sarHeight;
            int x = videoFormat.width * sarW;
            int y = videoFormat.height * sarH;
            int a = x, b = y, c;
            while ((c = a % b) != 0)
                a = b, b = c;
            x /= b;
            y /= b;
            const double ratio = (sarW >= sarH)
                ? videoFormat.height / (double)y
                : videoFormat.width / (double)x;
            const int disp_w = (int)(x * ratio + 0.5);
            const int disp_h = (int)(y * ratio + 0.5);
            sb.append(_T(" --display-dimensions \"0:%dx%d\""), disp_w, disp_h);
        }
        sb.append(_T(" \"%s\""), inVideo);

        for (int i = 0; i < (int)inAudios.size(); i++) {
            if (!audioTrackNames.empty() && !audioTrackNames[i].empty()) {
                sb.append(_T(" --track-name \"0:%s\""), audioTrackNames[i]);
            }
            if (!audioTrackLanguages.empty() && !audioTrackLanguages[i].empty()) {
                sb.append(_T(" --language \"0:%s\""), audioTrackLanguages[i]);
            }
            sb.append(_T(" \"%s\""), inAudios[i]);
        }
        for (int i = 0; i < (int)inSubs.size(); i++) {
            if (subsTitles[i] == _T("PGS")) {
                // PGSを既定にせず、後続言語やWhisperを含む既存のテキスト字幕の優先順位を保つ。
                // 同梱のmkvmerge v45でも使える旧名を指定する。v65以降も旧名に対応している。
                sb.append(_T(" --default-track 0:no"));
            }
            sb.append(_T(" --track-name \"0:%s\" \"%s\""), subsTitles[i], inSubs[i]);
        }
        if (muxerAddEncoderCmd) {
            const tstring toolVal = tstring(_T("Amatsukaze ")) + encoderName + _T(" ") + encoderOptions;
            const std::string toolUtf8 = tchar_to_string(toolVal, CP_UTF8);
            const std::string escaped = escapeXmlAttr(toolUtf8);
            const tstring tagPath = tmpdir + _T("/amt_mux_tool_tag.xml");
            const std::string xml = "<?xml version=\"1.0\"?><Tags><Tag><Simple><TagName>TOOL</TagName><TagString>" + escaped + "</TagString></Simple></Tag></Tags>";
            WriteUTF8File(tagPath, xml);
            sb.append(_T(" --global-tags \"%s\""), tagPath.c_str());
        }
        ret.push_back(std::make_pair(sb.str(), true));
        sb.clear();
    } else if (format == FORMAT_TSREPLACE) {
        tstring tmppath = inVideo;
        if (encoder == ENCODER_X262 && !tsreplaceMpegtsInput) {
            // x262のraw MPEG-2 ESへmkvmergeで時刻情報を付与してからtsreplaceへ渡す。
            sb.clear();
            sb.append(_T("\"%s\" -o \"%s\""), mkvmergepath, tmpout1path);
            if (timecodepath.size()) {
                sb.append(_T(" --timestamps \"0:%s\""), timecodepath);
            } else {
                sb.append(_T(" --default-duration \"0:%d/%dfps\""), videoFormat.frameRateNum, videoFormat.frameRateDenom);
            }
            sb.append(_T(" \"%s\""), inVideo);
            ret.push_back(std::make_pair(sb.str(), true));
            sb.clear();
            tmppath = tmpout1path;
        } else if (!encoderOutputInContainer && !tsreplaceMpegtsInput) {
            const bool needTimecode = (timecodepath.size() > 0);

            sb.clear();
            sb.append(_T("\"%s\""), mp4boxpath);
            sb.append(_T(" -brand mp42 -ab mp41 -ab iso2"));
            sb.append(_T(" -add \"%s#video:name=Video:forcesync"), inVideo);
            if (!encoderOutputInContainer) {
                if (videoFormat.fixedFrameRate) {
                    sb.append(_T(":fps=%d/%d"), videoFormat.frameRateNum, videoFormat.frameRateDenom);
                }
                //if (encoder == ENCODER_SVTAV1 && (!videoFormat.isSARUnspecified() || sarValid(userSAR))) {
                //    const int sarW = sarValid(userSAR) ? userSAR.first : videoFormat.sarWidth;
                //    const int sarH = sarValid(userSAR) ? userSAR.second : videoFormat.sarHeight;
                //    sb.append(_T(":par=%d:%d"), sarW, sarH);
                //}
            }
            sb.append(_T("\""));
            sb.append(_T(" -new \"%s\""), tmpout1path);
            ret.push_back(std::make_pair(sb.str(), true));
            sb.clear();
            tmppath = tmpout1path;

            if (needTimecode) {
                const tstring timelineeditorout = tmpout2path;
                // 必要ならtimelineeditorでtimecodeを埋め込む
                sb.append(_T("\"%s\""), timelineeditorpath)
                    .append(_T(" --track 1"))
                    .append(_T(" --timecode \"%s\""), timecodepath)
                    .append(_T(" --media-timescale %d"), timebase.first)
                    .append(_T(" --media-timebase %d"), timebase.second)
                    .append(_T(" \"%s\""), tmppath)
                    .append(_T(" \"%s\""), timelineeditorout);
                ret.push_back(std::make_pair(sb.str(), false));
                sb.clear();
                tmppath = timelineeditorout;
            }
        }
        sb.clear();
        sb.append(_T("\"%s\""), binpath);
        sb.append(_T(" -i \"%s\""), srcTSFilePath);
        sb.append(_T(" -r \"%s\""), tmppath);
        sb.append(_T(" --replace-format %s"), tsreplaceMpegtsInput
            ? _T("mpegts")
            : (encoder == ENCODER_X262 ? _T("matroska") : _T("mp4")));
        if (!tsreplaceCutList.empty()) {
            sb.append(_T(" --cut-list \"%s\""), tsreplaceCutList.c_str());
        }
        if (tsreplaceRemoveTypeD) {
            sb.append(_T(" --remove-typed"));
        }
        if (tsreplaceStartupPreroll > 0) {
            sb.append(_T(" --startup-preroll %d"), tsreplaceStartupPreroll);
        }
        sb.append(_T(" -o \"%s\""), outpath);
        ret.push_back(std::make_pair(sb.str(), true));
        sb.clear();
    } else { // M2TS or TS
        sb.append(_T(" \"%s\" \"%s\""), metapath, outpath);
        ret.push_back(std::make_pair(sb.str(), true));
        sb.clear();
    }

    return ret;
}

/* static */ tstring makeTimelineEditorArgs(
    const tstring& binpath,
    const tstring& inpath,
    const tstring& outpath,
    const tstring& timecodepath) {
    StringBuilderT sb;
    sb.append(_T("\"%s\""), binpath)
        .append(_T(" --track 1"))
        .append(_T(" --timecode \"%s\""), timecodepath)
        .append(_T(" \"%s\""), inpath)
        .append(_T(" \"%s\""), outpath);
    return sb.str();
}

/* static */ tstring cmOutMaskToString(int outmask) {
    struct OptionDesc {
        int bit;
        const tchar* text;
    };
    static const OptionDesc OPTIONS[] = {
        { 1, _T("通常") },
        { 2, _T("CMをカット") },
        { 4, _T("CMのみ出力") },
        { 8, _T("前後のCMのみカット") },
    };
    tstring desc;
    for (const auto& opt : OPTIONS) {
        if ((outmask & opt.bit) != 0) {
            if (desc.size()) desc.append(_T("/"));
            desc.append(opt.text);
        }
    }
    if (desc.empty()) {
        return (outmask == 0) ? _T("なし") : _T("不明");
    }
    return desc;
}
TempDirectory::TempDirectory(AMTContext& ctx, const tstring& tmpdir, bool noRemoveTmp, const tstring& resumeDir)
    : AMTObject(ctx)
    , path_(tmpdir)
    , initialized_(false)
    , noRemoveTmp_(noRemoveTmp)
    , resumeDir_(resumeDir) {}
TempDirectory::~TempDirectory() {
    if (!initialized_ || noRemoveTmp_) {
        return;
    }
    // 一時ファイルを削除
    ctx.clearTmpFiles();
    // ディレクトリ削除
    if (rmdirT(path_.c_str()) != 0) {
        ctx.warnF(_T("一時ディレクトリ削除に失敗: "), path_);
    }
}

void TempDirectory::Initialize() {
    if (initialized_) return;

    if (resumeDir_.size() > 0 && rgy_directory_exists(resumeDir_)) {
        path_ = resumeDir_;
        tstring abolutePath;
        const int sz = GetFullPathNameT(path_.c_str(), 0, 0, 0);
        if (sz == 0) {
            THROWF(IOException, "再開用一時ディレクトリの絶対パス取得に失敗: %s", path_);
        }
        abolutePath.resize(sz);
        GetFullPathNameT(path_.c_str(), sz, &abolutePath[0], 0);
        abolutePath.resize(sz - 1);
        path_ = pathNormalize(abolutePath);
        initialized_ = true;
        return;
    }

    for (int code = (int)time(NULL) & 0xFFFFFF; code > 0; code++) {
        auto path = genPath(path_, code);
        if (mkdirT(path.c_str()) == 0) {
            path_ = path;
            break;
        }
    }
    if (path_.size() == 0) {
        THROW(IOException, "一時ディレクトリ作成失敗");
    }

    tstring abolutePath;
    int sz = GetFullPathNameT(path_.c_str(), 0, 0, 0);
    abolutePath.resize(sz);
    GetFullPathNameT(path_.c_str(), sz, &abolutePath[0], 0);
    abolutePath.resize(sz - 1);
    path_ = pathNormalize(abolutePath);
    initialized_ = true;
}

tstring TempDirectory::path() const {
    if (!initialized_) {
        THROW(InvalidOperationException, "一時ディレクトリを作成していません");
    }
    return path_;
}

tstring TempDirectory::genPath(const tstring& base, int code) {
    return StringFormat(_T("%s/amt%d"), base, code);
}

/* static */ const char* GetCMSuffix(CMType cmtype) {
    switch (cmtype) {
    case CMTYPE_CM: return "-cm";
    case CMTYPE_NONCM: return "-main";
    case CMTYPE_EDGE_TRIM: return "-edge";
    case CMTYPE_BOTH: return "";
    default: break;
    }
    return "";
}

/* static */ const char* GetNicoJKSuffix(NicoJKType type) {
    switch (type) {
    case NICOJK_720S: return "-720S";
    case NICOJK_720T: return "-720T";
    case NICOJK_1080S: return "-1080S";
    case NICOJK_1080T: return "-1080T";
    default: break;
    }
    return "";
}
ConfigWrapper::ConfigWrapper(
    AMTContext& ctx,
    const Config& conf)
    : AMTObject(ctx)
    , conf(conf)
    , tmpDir(ctx, conf.workDir, conf.noRemoveTmp, conf.resumeDir) {
    if (conf.audioFormatChangeMode != AFC_SPLIT
        && (isEncodeAudio() || conf.format == FORMAT_TSREPLACE)) {
        ctx.info(_T("音声フォーマット変更設定は音声エンコードまたはtsreplace出力では無視し、splitとして扱います。"));
    }
    if (this->conf.encoderFilter != ENCODER_INVALID
        && this->conf.encoderFilter != ENCODER_QSVENC
        && this->conf.encoderFilter != ENCODER_NVENC
        && this->conf.encoderFilter != ENCODER_VCEENC) {
        THROW(ArgumentException, "エンコーダフィルタにはQSVEnc、NVEnc、VCEEncのみ指定できます");
    }
    if (conf.encoder == ENCODER_VCEENC) {
        // VA-APIを明示した場合はVCEEncへ--dynamic-rcを渡さない
        const auto options = SplitOptions(getEncoderOptions());
        for (size_t i = 0; i + 1 < options.size(); i++) {
            if (options[i] == L"--backend") {
                vceVaapi = options[i + 1] == L"vaapi";
            }
        }
    }
    if (this->conf.encoderParallel <= 0) {
        this->conf.encoderParallel = 1;
    }
    for (int cmtypei = 0; cmtypei < CMTYPE_MAX; cmtypei++) {
        if (conf.cmoutmask & (1 << cmtypei)) {
            cmtypes.push_back((CMType)cmtypei);
        }
    }
    for (int nicotypei = 0; nicotypei < NICOJK_MAX; nicotypei++) {
        if (conf.nicojkmask & (1 << nicotypei)) {
            nicojktypes.push_back((NicoJKType)nicotypei);
        }
    }
}

tstring ConfigWrapper::getMode() const {
    return conf.mode;
}

bool ConfigWrapper::isTsAnalyzeOnly() const {
    return conf.mode == TS_ANALYZE_MODE;
}

bool ConfigWrapper::isAnalysisOnly() const {
    return isTsAnalyzeOnly() || conf.mode == _T("cm");
}

tstring ConfigWrapper::getModeArgs() const {
    return conf.modeArgs;
}

tstring ConfigWrapper::getResumeDir() const {
    return conf.resumeDir;
}

tstring ConfigWrapper::getAnalysisCachePath() const {
    return conf.analysisCachePath;
}

tstring ConfigWrapper::getSrcFilePath() const {
    return conf.srcFilePath;
}

tstring ConfigWrapper::getSrcFileOriginalPath() const {
    return conf.srcFilePathOrg;
}

tstring ConfigWrapper::getOutInfoJsonPath() const {
    return conf.outInfoJsonPath;
}

tstring ConfigWrapper::getFilterScriptPath() const {
    return conf.filterScriptPath;
}

tstring ConfigWrapper::getPostFilterScriptPath() const {
    return conf.postFilterScriptPath;
}

ENUM_ENCODER ConfigWrapper::getEncoder() const {
    return conf.encoder;
}

tstring ConfigWrapper::getEncoderPath() const {
    return conf.encoderPath;
}

tstring ConfigWrapper::getEncoderOptions() const {
    // 同じエンコーダならフィルタオプションを前置して1プロセスで処理する
    if (isEncoderFilterEnabled() && !isEncoderFilterSeparate() && conf.encoderFilterOptions.size() > 0) {
        return conf.encoderOptions.size() > 0
            ? conf.encoderFilterOptions + _T(" ") + conf.encoderOptions
            : conf.encoderFilterOptions;
    }
    return conf.encoderOptions;
}

bool ConfigWrapper::isEncoderFilterEnabled() const {
    return conf.encoderFilter == ENCODER_QSVENC
        || conf.encoderFilter == ENCODER_NVENC
        || conf.encoderFilter == ENCODER_VCEENC;
}

bool ConfigWrapper::isEncoderFilterSeparate() const {
    return isEncoderFilterEnabled() && conf.encoderFilter != conf.encoder;
}

ENUM_ENCODER ConfigWrapper::getEncoderFilter() const {
    return conf.encoderFilter;
}

tstring ConfigWrapper::getEncoderFilterPath() const {
    return conf.encoderFilterPath;
}

tstring ConfigWrapper::getEncoderFilterOptions() const {
    return conf.encoderFilterOptions;
}

bool ConfigWrapper::isEncoderFilterDeinterlace() const {
    return conf.encoderFilterDeinterlace;
}

bool ConfigWrapper::getMuxerAddEncoderCmd() const {
    return conf.muxerAddEncoderCmd;
}

bool ConfigWrapper::getSARInContainerOnly() const {
    return conf.sarInContainerOnly;
}

std::pair<int, int> ConfigWrapper::getUserSAR() const {
    return conf.userSAR;
}

ENUM_AUDIO_ENCODER ConfigWrapper::getAudioEncoder() const {
    return conf.audioEncoder;
}

bool ConfigWrapper::isEncodeAudio() const {
    return conf.audioEncoder != AUDIO_ENCODER_NONE;
}

bool ConfigWrapper::isIgnoreVideoDisplayChanges() const {
    return conf.ignoreVideoDisplayChanges;
}

AUDIO_FORMAT_CHANGE_MODE ConfigWrapper::getAudioFormatChangeMode() const {
    return (isEncodeAudio() || conf.format == FORMAT_TSREPLACE)
        ? AFC_SPLIT : conf.audioFormatChangeMode;
}

tstring ConfigWrapper::getAudioEncoderPath() const {
    return conf.audioEncoderPath;
}

tstring ConfigWrapper::getAudioEncoderOptions() const {
    return conf.audioEncoderOptions;
}

bool ConfigWrapper::isExclusiveBatExec() const {
    return conf.exclusiveBatExec;
}

tstring ConfigWrapper::getPreEncBatchFile() const {
    return conf.preEncBatchFile;
}

ENUM_FORMAT ConfigWrapper::getFormat() const {
    return conf.format;
}

bool ConfigWrapper::getTsreplaceRemoveTypeD() const {
    return conf.tsreplaceRemoveTypeD;
}

int ConfigWrapper::getTsreplaceStartupPreroll() const {
    return conf.tsreplaceStartupPreroll;
}

bool ConfigWrapper::isMuxTsTempEnabled() const {
    return conf.muxTsTemp;
}

bool ConfigWrapper::getUseMKVWhenSubExist() const {
    return conf.useMKVWhenSubExist;
}

bool ConfigWrapper::isMpeg2PartialEnabled() const {
    return conf.mpeg2Partial;
}

bool ConfigWrapper::isFormatVFRSupported() const {
    return conf.format != FORMAT_M2TS && conf.format != FORMAT_TS;
}

tstring ConfigWrapper::getMuxerPath() const {
    return conf.muxerPath;
}

tstring ConfigWrapper::getTimelineEditorPath() const {
    return conf.timelineditorPath;
}

tstring ConfigWrapper::getMp4BoxPath() const {
    return conf.mp4boxPath;
}

tstring ConfigWrapper::getMkvMergePath() const {
    return conf.mkvmergePath;
}

tstring ConfigWrapper::getWhisperPath() const {
    return conf.whisperPath;
}

tstring ConfigWrapper::getWhisperModel() const {
    return conf.whisperModel;
}

tstring ConfigWrapper::getWhisperOption() const {
    return conf.whisperOption;
}

SUBTITLE_MODE ConfigWrapper::getSubtitleMode() const {
    return conf.subtitleMode;
}

bool ConfigWrapper::isWhisperParallelEnabled() const {
    return conf.whisperParallel;
}

tstring ConfigWrapper::getNicoConvAssPath() const {
    return conf.nicoConvAssPath;
}

tstring ConfigWrapper::getNicoJKAssPath() const {
    return conf.nicoJKAssPath;
}

bool ConfigWrapper::isNicoJKAssEnabled() const {
    return !conf.nicoJKAssPath.empty();
}

// 通常の実況取得にNicoConvASSを使うか(--nicoassを明示したときだけ)
bool ConfigWrapper::isNicoConvAssPreferred() const {
    return conf.nicoConvAssSpecified && !conf.nicoConvAssPath.empty();
}

tstring ConfigWrapper::getNicoConvChSidPath() const {
    return conf.nicoConvChSidPath;
}

bool ConfigWrapper::isSplitSub() const {
    return conf.splitSub;
}

bool ConfigWrapper::isTwoPass() const {
    return conf.twoPass;
}

bool ConfigWrapper::isAutoBitrate() const {
    return conf.autoBitrate;
}

bool ConfigWrapper::isChapterEnabled() const {
    return conf.chapter;
}

bool ConfigWrapper::isOutputChapterEnabled() const {
    return conf.outputChapter;
}

bool ConfigWrapper::isSubtitlesEnabled() const {
    return conf.subtitles;
}

bool ConfigWrapper::isPgsSubEnabled() const {
    return conf.pgsSub;
}

tstring ConfigWrapper::getPgsFontFamily() const {
    return conf.pgsFontFamily;
}

bool ConfigWrapper::isNicoJKEnabled() const {
    return conf.nicojkmask != 0;
}

bool ConfigWrapper::isUseNicoJKLog() const {
    return conf.useNicoJKLog;
}

int ConfigWrapper::getNicoJKMask() const {
    return conf.nicojkmask;
}

BitrateSetting ConfigWrapper::getBitrate() const {
    return conf.bitrate;
}

double ConfigWrapper::getBitrateCM() const {
    return conf.bitrateCM;
}

double ConfigWrapper::getCMQualityOffset() const {
    return conf.cmQualityOffset;
}

int ConfigWrapper::getCmCutOffsetFrames() const {
    return conf.cmCutOffsetFrames;
}

double ConfigWrapper::getX265TimeFactor() const {
    return conf.x265TimeFactor;
}

int ConfigWrapper::getServiceId() const {
    return conf.serviceId;
}

DecoderSetting ConfigWrapper::getDecoderSetting() const {
    return conf.decoderSetting;
}

int ConfigWrapper::getAudioBitrateInKbps() const {
    return conf.audioBitrateInKbps;
}

int ConfigWrapper::getNumEncodeBufferFrames() const {
    return conf.numEncodeBufferFrames;
}

int ConfigWrapper::getEncoderParallel() const {
    return conf.encoderParallel;
}

int ConfigWrapper::getMinOutputDuration() const {
    return conf.minOutputDuration;
}

const std::vector<tstring>& ConfigWrapper::getLogoPath() const {
    return conf.logoPath;
}

const std::vector<tstring>& ConfigWrapper::getEraseLogoPath() const {
    return conf.eraseLogoPath;
}

bool ConfigWrapper::isIgnoreNoLogo() const {
    return conf.ignoreNoLogo;
}

bool ConfigWrapper::isIgnoreNoDrcsMap() const {
    return conf.ignoreNoDrcsMap;
}

bool ConfigWrapper::isIgnoreNicoJKError() const {
    return conf.ignoreNicoJKError;
}

bool ConfigWrapper::isPmtCutEnabled() const {
    return conf.pmtCutSideRate[0] > 0 || conf.pmtCutSideRate[1] > 0;
}

const double* ConfigWrapper::getPmtCutSideRate() const {
    return conf.pmtCutSideRate;
}

bool ConfigWrapper::isLooseLogoDetection() const {
    return conf.looseLogoDetection;
}

bool ConfigWrapper::isNoLogoInCM() const {
    return conf.noLogoInCM;
}

bool ConfigWrapper::isNoDelogo() const {
    return conf.noDelogo;
}

bool ConfigWrapper::isParallelLogoAnalysis() const {
    return conf.parallelLogoAnalysis;
}

int ConfigWrapper::getNumParallelLogoAnalysis() const {
    return conf.numParallelLogoAnalysis;
}
bool ConfigWrapper::isDirectLogoAnalysis() const {
    return conf.directLogoAnalysis;
}
int ConfigWrapper::getMaxFadeLength() const {
    return conf.maxFadeLength;
}
bool ConfigWrapper::isAutoLogoDetectEnabled() const {
    return conf.autoLogoDetect != 0;
}
int ConfigWrapper::getAutoLogoDetect() const {
    return conf.autoLogoDetect;
}
int ConfigWrapper::getAutoLogoDetectSearchFrames() const {
    return conf.autoLogoDetectSearchFrames;
}
int ConfigWrapper::getAutoLogoDetectDivX() const {
    return conf.autoLogoDetectDivX;
}
int ConfigWrapper::getAutoLogoDetectDivY() const {
    return conf.autoLogoDetectDivY;
}
int ConfigWrapper::getAutoLogoDetectBlockSize() const {
    return conf.autoLogoDetectBlockSize;
}
int ConfigWrapper::getAutoLogoDetectThreshold() const {
    return conf.autoLogoDetectThreshold;
}
int ConfigWrapper::getAutoLogoDetectMarginX() const {
    return conf.autoLogoDetectMarginX;
}
int ConfigWrapper::getAutoLogoDetectMarginY() const {
    return conf.autoLogoDetectMarginY;
}

tstring ConfigWrapper::getChapterExePath() const {
    return conf.chapterExePath;
}

tstring ConfigWrapper::getChapterExeOptions() const {
    return conf.chapterExeOptions;
}

tstring ConfigWrapper::getJoinLogoScpPath() const {
    return conf.joinLogoScpPath;
}

tstring ConfigWrapper::getJoinLogoScpCmdPath() const {
    return conf.joinLogoScpCmdPath;
}

tstring ConfigWrapper::getJoinLogoScpOptions() const {
    return conf.joinLogoScpOptions;
}

tstring ConfigWrapper::getTrimAVSPath() const {
    return conf.trimavsPath;
}

tstring ConfigWrapper::getDivFilePath() const {
    return conf.divFilePath;
}

bool ConfigWrapper::isCopyTrimAVSEnabled() const {
    return conf.copyTrimAVS;
}

bool ConfigWrapper::isOutputChapterExeEnabled() const {
    return conf.outputChapterExe;
}

tstring ConfigWrapper::getChapterExeOutputPath(int vindex) const {
    // 入力TSと同じディレクトリに、映像番号付きで出力する (例: program.ts.chapter_exe0.txt)
    return StringFormat(_T("%s.chapter_exe%d.txt"), getSrcFileOriginalPath().c_str(), vindex);
}

bool ConfigWrapper::isWebVTTEnabled() const {
    return conf.webvtt;
}

tstring ConfigWrapper::getTsReadExPath() const {
    return conf.tsreadexPath;
}

tstring ConfigWrapper::getB24ToVttPath() const {
    return conf.b24tovttPath;
}

tstring ConfigWrapper::getPsisiarcPath() const {
    return conf.psisiarcPath;
}

const std::vector<CMType>& ConfigWrapper::getCMTypes() const {
    return cmtypes;
}

const std::vector<NicoJKType>& ConfigWrapper::getNicoJKTypes() const {
    return nicojktypes;
}

int ConfigWrapper::getMaxFrames() const {
    return conf.maxframes;
}

pipe_handle_t ConfigWrapper::getInPipe() const {
    return conf.inPipe;
}

pipe_handle_t ConfigWrapper::getOutPipe() const {
    return conf.outPipe;
}

int ConfigWrapper::getAffinityGroup() const {
    return conf.affinityGroup;
}

uint64_t ConfigWrapper::getAffinityMask() const {
    return conf.affinityMask;
}

bool ConfigWrapper::isDumpStreamInfo() const {
    return conf.dumpStreamInfo;
}

bool ConfigWrapper::isNoRemoveTmp() const {
    return conf.noRemoveTmp;
}

bool ConfigWrapper::isSystemAvsPlugin() const {
    return conf.systemAvsPlugin;
}

AMT_PRINT_PREFIX ConfigWrapper::getPrintPrefix() const {
    return conf.printPrefix;
}

tstring ConfigWrapper::getTmpDir() const {
    return tmpDir.path();
}

tstring ConfigWrapper::getAudioFilePath() const {
    return regtmp(StringFormat(_T("%s/audio.dat"), tmpDir.path()));
}

tstring ConfigWrapper::getWaveFilePath() const {
    return regtmp(StringFormat(_T("%s/audio.wav"), tmpDir.path()));
}

tstring ConfigWrapper::getIntVideoFilePath(int index) const {
    return regtmp(StringFormat(_T("%s/i%d.mpg"), tmpDir.path(), index));
}

tstring ConfigWrapper::getStreamInfoPath() const {
    return conf.outVideoPath + _T("-streaminfo.dat");
}

tstring ConfigWrapper::getTmpStreamInfoPath() const {
    return regtmp(StringFormat(_T("%s/streaminfo.dat"), tmpDir.path()));
}

tstring ConfigWrapper::getTmpResumePath() const {
    return regtmp(StringFormat(_T("%s/resume.dat"), tmpDir.path()));
}

tstring ConfigWrapper::getEncVideoFilePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.raw"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getEncVideoOptionFilePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.opt.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getAfsTimecodePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.timecode.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getAvsTmpPath(EncodeFileKey key) const {
    auto str = StringFormat(_T("%s/v%d-%d-%d%s.avstmp"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm));
    ctx.registerTmpFile(str + _T("*"));
    return str;
}

tstring ConfigWrapper::getAvsDurationPath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.avstmp"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)) + _T(".duration.txt"));
}

tstring ConfigWrapper::getAvsTimecodePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.avstmp"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)) + _T(".timecode.txt"));
}

tstring ConfigWrapper::getEncoderFilterTimecodePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/v%d-%d-%d%s.encoderfilter.timecode.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getFilterAvsPath(EncodeFileKey key) const {
    auto str = StringFormat(_T("%s/vfilter%d-%d-%d%s.avs"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm));
    ctx.registerTmpFile(str);
    return str;
}

tstring ConfigWrapper::getEncStatsFilePath(EncodeFileKey key) const {
    auto str = StringFormat(_T("%s/s%d-%d-%d%s.log"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm));
    ctx.registerTmpFile(str);
    // x264は.mbtreeも生成するので
    ctx.registerTmpFile(str + _T(".mbtree"));
    // x265は.cutreeも生成するので
    ctx.registerTmpFile(str + _T(".cutree"));
    return str;
}

tstring ConfigWrapper::getIntAudioFilePath(EncodeFileKey key, int aindex, ENUM_AUDIO_ENCODER encoder) const {
    return regtmp(StringFormat((encoder == AUDIO_ENCODER_OPUSENC) ? _T("%s/a%d-%d-%d-%d%s.opus") : _T("%s/a%d-%d-%d-%d%s.aac"),
        tmpDir.path(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpASSFilePath(EncodeFileKey key, int langindex) const {
    return regtmp(StringFormat(_T("%s/c%d-%d-%d-%d%s.ass"),
        tmpDir.path(), key.video, key.format, key.div, langindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpSRTFilePath(EncodeFileKey key, int langindex) const {
    return regtmp(StringFormat(_T("%s/c%d-%d-%d-%d%s.srt"),
        tmpDir.path(), key.video, key.format, key.div, langindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpPGSFilePath(EncodeFileKey key, int langindex) const {
    return regtmp(StringFormat(_T("%s/c%d-%d-%d-%d%s.sup"),
        tmpDir.path(), key.video, key.format, key.div, langindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpAMTSourcePath(int vindex) const {
    return regtmp(StringFormat(_T("%s/amts%d.dat"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpSourceAVS8bitPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/amts%d_8bit.avs"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpSourceAVSPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/amts%d.avs"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpLogoFramePath(int vindex, int logoIndex) const {
    if (logoIndex == -1) {
        return regtmp(StringFormat(_T("%s/logof%d.txt"), tmpDir.path(), vindex));
    }
    return regtmp(StringFormat(_T("%s/logof%d-%d.txt"), tmpDir.path(), vindex, logoIndex));
}

tstring ConfigWrapper::getTmpChapterExePath(int vindex) const {
    return regtmp(StringFormat(_T("%s/chapter_exe%d.txt"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpChapterExeOutPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/chapter_exe_o%d.txt"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpChapterExeErrPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/chapter_exe_e%d.txt"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpTrimAVSPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/trim%d.avs"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpJlsPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/jls%d.txt"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpDivPath(int vindex) const {
    return regtmp(StringFormat(_T("%s/div%d.txt"), tmpDir.path(), vindex));
}

tstring ConfigWrapper::getTmpChapterPath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/chapter%d-%d-%d%s.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpRawTSPath() const {
    return regtmp(StringFormat(_T("%s/raw.ts"), tmpDir.path()));
}

tstring ConfigWrapper::getTmpTsReadExDumpPath() const {
    return regtmp(StringFormat(_T("%s/tsreadex_dump.txt"), tmpDir.path()));
}

tstring ConfigWrapper::getTmpB24CutChapterPath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/b24cut%d-%d-%d%s.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpTSReplaceCutListPath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/tsreplace-cut%d-%d-%d%s.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpVTTFilePath(EncodeFileKey key, int langindex) const {
    return regtmp(StringFormat(_T("%s/vtt%d-%d-%d-%d%s.vtt"),
        tmpDir.path(), key.video, key.format, key.div, langindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpPSCFilePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/vtt%d-%d-%d%s.psc"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

// Whisper (字幕生成) 用一時ディレクトリ
tstring ConfigWrapper::getTmpWhisperDir() const {
    auto dir = StringFormat(_T("%s/whisper"), tmpDir.path());
    // ディレクトリ作成 (既に存在してもOK)
    mkdirT(dir.c_str());
    return dir;
}

// WhisperのJSON出力ファイル
tstring ConfigWrapper::getTmpWhisperJsonPath(EncodeFileKey key, int aindex) const {
    return regtmp(StringFormat(_T("%s/a%d-%d-%d-%d%s.json"),
        getTmpWhisperDir(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpWhisperFilenameWithoutExt(EncodeFileKey key, int aindex) const {
    return regtmp(StringFormat(_T("%s/a%d-%d-%d-%d%s"),
        getTmpWhisperDir(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpWhisperSrtPath(EncodeFileKey key, int aindex) const {
    return regtmp(StringFormat(_T("%s/a%d-%d-%d-%d%s.srt"),
        getTmpWhisperDir(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpWhisperWavPath(EncodeFileKey key, int aindex) const {
    return regtmp(StringFormat(_T("%s/a%d-%d-%d-%d%s.wav"),
        getTmpWhisperDir(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpWhisperVttPath(EncodeFileKey key, int aindex) const {
    return regtmp(StringFormat(_T("%s/a%d-%d-%d-%d%s.vtt"),
        getTmpWhisperDir(), key.video, key.format, key.div, aindex, GetCMSuffix(key.cm)));
}

tstring ConfigWrapper::getTmpNicoJKASSPath(NicoJKType type) const {
    return regtmp(StringFormat(_T("%s/nicojk%s.ass"), tmpDir.path(), GetNicoJKSuffix(type)));
}

tstring ConfigWrapper::getTmpNicoJKASSPath(EncodeFileKey key, NicoJKType type) const {
    return regtmp(StringFormat(_T("%s/nicojk%d-%d-%d%s%s.ass"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm), GetNicoJKSuffix(type)));
}

tstring ConfigWrapper::getVfrTmpFile1Path(EncodeFileKey key, ENUM_FORMAT format) const {
    return regtmp(StringFormat(_T("%s/t1%d-%d-%d%s.%s"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm), getOutputExtention(format)));
}

tstring ConfigWrapper::getVfrTmpFile2Path(EncodeFileKey key, ENUM_FORMAT format) const {
    return regtmp(StringFormat(_T("%s/t2%d-%d-%d%s.%s"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm), getOutputExtention(format)));
}

tstring ConfigWrapper::getM2tsMetaFilePath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/t%d-%d-%d%s.meta"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

const tchar* ConfigWrapper::getOutputExtention(ENUM_FORMAT format) const {
    switch (format) {
    case FORMAT_MP4: return _T("mp4");
    case FORMAT_MKV: return _T("mkv");
    case FORMAT_M2TS: return _T("m2ts");
    case FORMAT_TS: return _T("ts");
    case FORMAT_TSREPLACE: return _T("ts");
    }
    return _T("amatsukze");
}

tstring ConfigWrapper::getOutFileBaseWithoutPrefix() const {
    return conf.outVideoPath;
}

tstring ConfigWrapper::getOutFileBase(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const {
    StringBuilderT sb;
    sb.append(_T("%s"), conf.outVideoPath);
    if (key.format > 0) {
        sb.append(_T("-%d"), key.format);
    }
    if (keyMax.div > 1) {
        sb.append(_T("_div%d"), key.div + 1);
    }
    sb.append(_T("%s"), GetCMSuffix(key.cm));
    if (format == FORMAT_TSREPLACE) {
        switch (codec) {
        case VS_MPEG2: sb.append(_T(".mpeg2")); break;
        case VS_H264: sb.append(_T(".h264")); break;
        case VS_H265: sb.append(_T(".hevc")); break;
        case VS_AV1: sb.append(_T(".av1")); break;
        default:sb.append(_T(".replace")); break;
        }
    }
    return sb.str();
}

tstring ConfigWrapper::getOutFilePath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const {
    return getOutFileBase(key, keyMax, format, codec) + tstring(_T(".")) + getOutputExtention(format);
}

tstring ConfigWrapper::getOutASSPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx, NicoJKType jktype) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    if (langidx < 0) {
        sb.append(_T("-nicojk%s"), GetNicoJKSuffix(jktype));
    } else if (langidx > 0) {
        sb.append(_T("-%d"), langidx);
    }
    sb.append(_T(".ass"));
    return sb.str();
}

tstring ConfigWrapper::getOutWebVTTPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    if (langidx > 0) {
        sb.append(_T("-%d"), langidx);
    }
    sb.append(_T(".vtt"));
    return sb.str();
}

tstring ConfigWrapper::getOutSrtGenPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    if (langidx > 0) {
        sb.append(_T("-%d"), langidx);
    }
    sb.append(_T("-gen.srt"));
    return sb.str();
}

tstring ConfigWrapper::getOutWebVTTGenPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    if (langidx > 0) {
        sb.append(_T("-%d"), langidx);
    }
    sb.append(_T("-gen.vtt"));
    return sb.str();
}

tstring ConfigWrapper::getOutPSCFilePath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    sb.append(_T(".psc"));
    return sb.str();
}

tstring ConfigWrapper::getOutChapterPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const {
    StringBuilderT sb;
    sb.append(_T("%s"), getOutFileBase(key, keyMax, format, codec));
    sb.append(_T(".chapter.txt"));
    return sb.str();
}

// 接尾辞はgetOutFileBaseと同じ規則で付与する
tstring ConfigWrapper::getCMOnlyChapterPath(EncodeFileKey key, EncodeFileKey keyMax) const {
    StringBuilderT sb;
    sb.append(_T("%s"), pathRemoveExtension(conf.srcFilePathOrg));
    if (key.format > 0) {
        sb.append(_T("-%d"), key.format);
    }
    if (keyMax.div > 1) {
        sb.append(_T("_div%d"), key.div + 1);
    }
    sb.append(_T("%s"), GetCMSuffix(key.cm));
    sb.append(_T(".chapter.txt"));
    return sb.str();
}

tstring ConfigWrapper::getOutSummaryPath() const {
    return StringFormat(_T("%s.txt"), conf.outVideoPath);
}

tstring ConfigWrapper::getDRCSMapPath() const {
    return conf.drcsMapPath;
}

tstring ConfigWrapper::getDRCSOutPath(const std::string& md5) const {
    return StringFormat(_T("%s/%s.bmp"), conf.drcsOutPath, md5);
}

bool ConfigWrapper::isDumpFilter() const {
    return conf.dumpFilter;
}

tstring ConfigWrapper::getFilterGraphDumpPath(EncodeFileKey key) const {
    return regtmp(StringFormat(_T("%s/graph%d-%d-%d%s.txt"),
        tmpDir.path(), key.video, key.format, key.div, GetCMSuffix(key.cm)));
}

bool ConfigWrapper::isZoneAvailable() const {
    return isZoneWithoutBitrateAvailable() || isZoneWithQualityAvailable();
}

bool ConfigWrapper::isZoneWithoutBitrateAvailable() const {
    return conf.encoder == ENCODER_X264 || conf.encoder == ENCODER_X262 || conf.encoder == ENCODER_X265;
}

bool ConfigWrapper::isZoneWithQualityAvailable() const {
    return conf.encoder == ENCODER_NVENC || conf.encoder == ENCODER_QSVENC
        || (conf.encoder == ENCODER_VCEENC && !vceVaapi);
}

bool ConfigWrapper::isZoneTimeBased() const {
    // エンコーダフィルタが別プロセスの場合、本エンコーダの入力はフィルタ出力フレームとなるため、
    // フィルタがフレーム数を変えるとゾーンのフレーム番号がずれる (VFRでは事前補正も不可能)
    // QSVEnc/NVEnc/VCEEncは--dynamic-rcの時刻指定に対応しており、
    // フィルタ出力y4mのタイムスタンプ(--y4m-timestamp)で実時刻が伝わるため、時刻でゾーンを指定する
    return isEncoderFilterSeparate() && isZoneWithQualityAvailable();
}

bool ConfigWrapper::isEncoderSupportVFR() const {
    return conf.encoder == ENCODER_X264 || conf.encoder == ENCODER_X262;
}

// 目標ビットレートにVFR補正(vfrBitrateScale)を掛ける必要があるか
// 本エンコーダがタイムコードを受け取れば、エンコーダ側が実時間でレート制御するため補正は不要。
// ただしエンコーダフィルタが別プロセスの場合、フィルタがフレーム数を変え得るため
// 本エンコーダにはタイムコードを渡しておらず、VFR対応エンコーダであっても補正が必要
// (ゾーンの生成・適用条件はフィルタ出力のフレーム番号を基準とするため、こちらとは分けている)
bool ConfigWrapper::isVFRBitrateScaleNeeded() const {
    return isEncoderSupportVFR() == false || isEncoderFilterSeparate();
}

bool ConfigWrapper::isBitrateCMEnabled() const {
    return conf.bitrateCM != 1.0 || conf.cmQualityOffset != 0.0;
}

// --dynamic-rcに渡す区間指定を生成する
// フレーム番号指定は両端閉区間 [start, end] のため終端は-1する
// 時刻指定は半開区間 [start, end) のため終端はそのまま渡す
static std::string makeDynamicRcRange(const BitrateZone& zone, bool timeBased) {
    char buf[128];
    if (timeBased && zone.hasTimeRange()) {
        snprintf(buf, sizeof(buf), "start-time=%f,end-time=%f", zone.startSec, zone.endSec);
    } else {
        snprintf(buf, sizeof(buf), "%d:%d", zone.startFrame, zone.endFrame - 1);
    }
    return std::string(buf);
}

tstring ConfigWrapper::getOptions(
    int numFrames,
    VIDEO_STREAM_FORMAT srcFormat, double srcBitrate, bool pulldown,
    int pass, const std::vector<BitrateZone>& zones, const tstring& optionFilePath, double vfrBitrateScale,
    EncodeFileKey key, const EncoderOptionInfo& eoInfo, bool chunkIsCM) const {
    StringBuilderT sb;
    const auto encoderOptions = getEncoderOptions();
    sb.append(_T("%s"), encoderOptions);
    double targetBitrate = 0;
    if (conf.autoBitrate) {
        targetBitrate = conf.bitrate.getTargetBitrate(srcFormat, srcBitrate);
        if (isVFRBitrateScaleNeeded()) {
            // 本エンコーダにタイムコードを渡さない場合のビットレートのVFR調整
            targetBitrate *= vfrBitrateScale;
        }
        if ((key.cm == CMTYPE_CM && !isZoneAvailable()) || chunkIsCM) {
            targetBitrate *= conf.bitrateCM;
        }
        double maxBitrate = std::max(targetBitrate * 2, srcBitrate);
        if (conf.encoder == ENCODER_QSVENC) {
            sb.append(_T(" --la %d --maxbitrate %d"), (int)targetBitrate, (int)maxBitrate);
        } else if (conf.encoder == ENCODER_NVENC) {
            sb.append(_T(" --vbrhq %d --maxbitrate %d"), (int)targetBitrate, (int)maxBitrate);
        } else if (conf.encoder == ENCODER_VCEENC) {
            sb.append(_T(" --vbr %d --max-bitrate %d"), (int)targetBitrate, (int)maxBitrate);
        } else if (conf.encoder == ENCODER_SVTAV1) {
            sb.append(_T(" -rc 2 -tbr %d"), (int)(targetBitrate * 1000));
        } else {
            sb.append(_T(" --bitrate %d --vbv-maxrate %d --vbv-bufsize %d"),
                (int)targetBitrate, (int)maxBitrate, (int)maxBitrate);
        }
    }
    if (pass >= 0) {
        sb.append(_T(" --pass %d --stats \"%s\""),
            pass, getEncStatsFilePath(key));
    }
    if (zones.size() &&
        isZoneAvailable() && // エンコーダが--zones/--dynamic-rcに対応しているか?
        (isEncoderSupportVFR() == false || isBitrateCMEnabled())) { // VFR調整が必要 あるいは CMビットレート調整(品質オフセット含む)が必要
        if (isZoneWithoutBitrateAvailable()) { // x264/x265
            //ctx.info("getOptions: ApplyZone x264/x265");
            // x264/265
            // ここではzone.bitrateは倍率の意味、1.0なら無効
            // 有効なzoneの指定があるか探す
            if (std::find_if(zones.begin(), zones.end(), [](const auto& z) { return z.bitrate != 1.0; }) != zones.end()) {
                sb.append(_T(" --zones "));
                bool zoneAdded = false;
                for (int i = 0; i < (int)zones.size(); i++) {
                    const auto& zone = zones[i];
                    if (zone.bitrate != 1.0) { 
                        sb.append(_T("%s%d,%d,b=%.3g"), (zoneAdded) ? "/" : "",
                            zone.startFrame, zone.endFrame - 1, zone.bitrate);
                        zoneAdded = true;
                    }
                }
            }
        } else if (isZoneWithQualityAvailable() && optionFilePath.length() > 0) {
            //ctx.info("getOptions: ApplyZone QSVEnc/NVEnc/VCEEnc");
            // QSVEnc/NVEnc/VCEEnc
            // 経路B(エンコーダフィルタが別プロセス)ではフレーム番号がずれるため時刻でゾーンを指定する
            const bool zoneTimeBased = isZoneTimeBased();
            const auto rcMode = getRCMode(conf.encoder, conf.autoBitrate ? "vbr" : eoInfo.rcMode);
            if (rcMode) {
                // --dynamic-rcが増えすぎた時に備え、ファイル渡しする
                const int rcValueMin = rcMode->valueMin;
                const int rcValueMax = getRCModeValueMax(conf.encoder, rcMode, eoInfo);
                bool addOptFileCmd = false;
                std::unique_ptr<FILE, std::function<void(FILE*)>> fp(_tfopen(optionFilePath.c_str(), _T("w")), [](FILE* f) { if (f) fclose(f); });
                if (!fp) {
                    THROW(RuntimeException, "エンコーダのオプションファイルを開けません");
                }
                if (rcMode->isBitrateMode) {
                    const double baseBitrate = conf.autoBitrate ? targetBitrate : eoInfo.rcModeValue[0];
                    for (const auto& zone : zones) {
                        // VCEEncはゾーン境界でエンコーダを再初期化するため、倍率が等倍の区間は省く
                        if (conf.encoder == ENCODER_VCEENC && zone.bitrate == 1.0) continue;
                        fprintf(fp.get(), " --dynamic-rc %s,%s=%d\n",
                            makeDynamicRcRange(zone, zoneTimeBased).c_str(), rcMode->name,
                            (int)std::round(baseBitrate * zone.bitrate));
                        addOptFileCmd = true;
                    }
                } else {
                    for (int i = 0; i < (int)zones.size(); i++) {
                        const auto& zone = zones[i];
                        if (zone.qualityOffset == 0.0) continue;
                        addOptFileCmd = true;
                        if (std::string(rcMode->name) == "cqp") {
                            fprintf(fp.get(), " --dynamic-rc %s,%s=%d:%d:%d\n",
                                makeDynamicRcRange(zone, zoneTimeBased).c_str(), rcMode->name,
                                std::min(std::max((int)std::round(eoInfo.rcModeValue[0] + zone.qualityOffset), rcValueMin), rcValueMax),
                                std::min(std::max((int)std::round(eoInfo.rcModeValue[1] + zone.qualityOffset), rcValueMin), rcValueMax),
                                std::min(std::max((int)std::round(eoInfo.rcModeValue[2] + zone.qualityOffset), rcValueMin), rcValueMax));
                        } else if (rcMode->isFloat) {
                            fprintf(fp.get(), " --dynamic-rc %s,%s=%f\n",
                                makeDynamicRcRange(zone, zoneTimeBased).c_str(), rcMode->name,
                                std::min(std::max(eoInfo.rcModeValue[0] + zone.qualityOffset, (double)rcValueMin), (double)rcValueMax));
                        } else {
                            fprintf(fp.get(), " --dynamic-rc %s,%s=%d\n",
                                makeDynamicRcRange(zone, zoneTimeBased).c_str(), rcMode->name,
                                std::min(std::max((int)std::round(eoInfo.rcModeValue[0] + zone.qualityOffset), rcValueMin), rcValueMax));
                        }
                    }
                }
                if (addOptFileCmd) {
                    sb.append(_T(" --option-file \"%s\""), optionFilePath);
                }
            }
        }
    }
    // x264/x265は--zonesで品質オフセットは指定できない、またSVT-AV1にはそもそもzonesがない
    // しかし、CM分離時は--crfを直接上書きすることで対応可能
    if ((key.cm == CMTYPE_CM || chunkIsCM)
        && (conf.encoder == ENCODER_X264 || conf.encoder == ENCODER_X262 || conf.encoder == ENCODER_X265 || conf.encoder == ENCODER_SVTAV1)) {
        //ctx.infoF("getOptions: ApplyZone CM eoInfo.rcMode %s, cmQualityOffset %f", eoInfo.rcMode, conf.cmQualityOffset);
        if (auto rcMode = getRCMode(conf.encoder, eoInfo.rcMode); rcMode && !rcMode->isBitrateMode && conf.cmQualityOffset != 0.0) {
            const tstring rcModeName = char_to_tstring(rcMode->name);
            if (rcMode->isFloat) {
                sb.append(_T(" --%s %f"), rcModeName,
                    std::min(std::max(eoInfo.rcModeValue[0] + conf.cmQualityOffset, (double)rcMode->valueMin), (double)rcMode->valueMax));
            } else {
                sb.append(_T(" --%s %d"), rcModeName,
                    std::min(std::max((int)std::round(eoInfo.rcModeValue[0] + conf.cmQualityOffset), rcMode->valueMin), rcMode->valueMax));
            }
        }
    }
    if (numFrames > 0) {
        switch (conf.encoder) {
        case ENCODER_X264:
        case ENCODER_X262:
        case ENCODER_X265:
        case ENCODER_QSVENC:
        case ENCODER_NVENC:
        case ENCODER_VCEENC:
        case ENCODER_SVTAV1:
            sb.append(_T(" --frames %d"), numFrames);
            break;
        default:
            break;
        }
    }
    return sb.str();
}

void ConfigWrapper::dump() const {
    ctx.info(_T("[設定]"));
    if (conf.mode != _T("ts")) {
        ctx.infoF(_T("Mode: %s"), conf.mode);
    }
    const auto dumpInputSettings = [&]() {
        if (conf.serviceId > 0) {
            ctx.infoF(_T("サービスID: %d"), conf.serviceId);
        } else {
            ctx.info(_T("サービスID: 指定なし"));
        }
        ctx.infoF(_T("デコーダ: MPEG2:%s H264:%s HEVC:%s"),
            decoderToString(conf.decoderSetting.mpeg2),
            decoderToString(conf.decoderSetting.h264),
            decoderToString(conf.decoderSetting.hevc));
    };
    ctx.infoF(_T("入力: %s"), conf.srcFilePath);
    if (conf.srcFilePath != conf.srcFilePathOrg) {
        ctx.infoF(_T("入力 (オリジナル): %s"), conf.srcFilePathOrg);
    }
    if (isTsAnalyzeOnly()) {
        ctx.infoF(_T("一時フォルダ: %s"), tmpDir.path());
        dumpInputSettings();
        return;
    }
    ctx.infoF(_T("出力: %s"), conf.outVideoPath);
    ctx.infoF(_T("一時フォルダ: %s"), tmpDir.path());
    ctx.infoF(_T("出力フォーマット: %s%s"),
        formatToString(conf.format),
        (conf.useMKVWhenSubExist) ? _T(" (字幕ありではMKV)") : _T(""));
    ctx.infoF(_T("エンコーダ: %s (%s)"), conf.encoderPath, encoderToString(conf.encoder));
    ctx.infoF(_T("エンコーダオプション: %s"), conf.encoderOptions);
    if (isEncoderFilterEnabled()) {
        ctx.infoF(_T("エンコーダフィルタ: %s (%s)"), conf.encoderFilterPath, encoderToString(conf.encoderFilter));
        ctx.infoF(_T("エンコーダフィルタオプション: %s"), conf.encoderFilterOptions);
        ctx.infoF(_T("エンコーダフィルタインタレ解除: %s"), conf.encoderFilterDeinterlace ? _T("あり") : _T("なし"));
    }
    if (conf.userSAR.first > 0 && conf.userSAR.second > 0) {
        ctx.infoF(_T("ユーザー指定SAR: %d:%d"), conf.userSAR.first, conf.userSAR.second);
    }
    if (conf.autoBitrate) {
        ctx.infoF(_T("自動ビットレート: 有効 (%g:%g:%g)"),
            conf.bitrate.a, conf.bitrate.b, conf.bitrate.h264);
    } else {
        ctx.info(_T("自動ビットレート: 無効"));
    }
    ctx.infoF(_T("エンコード/出力: %s/%s"),
        conf.twoPass ? _T("2パス") : _T("1パス"),
        cmOutMaskToString(conf.cmoutmask).c_str());
    ctx.infoF(_T("エンコード分割並列: %d"), conf.encoderParallel);
    ctx.infoF(_T("出力する最短区間: %d秒"), conf.minOutputDuration);
    if (conf.cmCutOffsetFrames > 0) {
        ctx.infoF(_T("CMカット点の自動オフセット: %dフレーム内側"), conf.cmCutOffsetFrames);
    }
    ctx.infoF(_T("カット境界再エンコード: %s"), conf.mpeg2Partial ? _T("有効") : _T("無効"));
    const bool logoRequiredForChapter = conf.chapter && (!conf.noLogoInCM || !conf.noDelogo);
    ctx.infoF(_T("チャプター解析: %s%s"),
        conf.chapter ? _T("有効") : _T("無効"),
        (logoRequiredForChapter && !conf.ignoreNoLogo) ? _T("（ロゴ必須）") : _T(""));
    if (conf.chapter) {
        for (int i = 0; i < (int)conf.logoPath.size(); i++) {
            ctx.infoF(_T("logo%d: %s"), (i + 1), conf.logoPath[i]);
        }
    }
    ctx.infoF(_T("CM解析でロゴを使用: %s"), conf.noLogoInCM ? _T("しない") : _T("する"));
    ctx.infoF(_T("ロゴ消し: %s"), conf.noDelogo ? _T("しない") : _T("する"));
    ctx.infoF(_T("並列ロゴ解析: %s"), conf.parallelLogoAnalysis ? (conf.numParallelLogoAnalysis > 0 ? StringFormat(_T("%d並列"), conf.numParallelLogoAnalysis) : _T("オン")) : _T("オフ"));
    ctx.infoF(_T("AVFrame直接ロゴ解析: %s"), conf.directLogoAnalysis ? _T("オン") : _T("オフ"));
    if (conf.audioEncoder != AUDIO_ENCODER_NONE) {
        ctx.infoF(_T("音声: %s (%s)"), conf.audioEncoderPath, audioEncoderToString(conf.audioEncoder));
        if (conf.audioBitrateInKbps > 0) {
            ctx.infoF(_T("音声エンコーダビットレート: %d kbps"), conf.audioBitrateInKbps);
        }
        ctx.infoF(_T("音声エンコーダオプション: %s"), conf.audioEncoderOptions);
    }
    ctx.infoF(_T("字幕: %s"), conf.subtitles ? _T("有効") : _T("無効"));
    if (conf.subtitles) {
        ctx.infoF(_T("PGS字幕出力(MKV): %s"), conf.pgsSub ? _T("有効") : _T("無効"));
        if (!conf.pgsFontFamily.empty()) {
            ctx.infoF(_T("PGS字幕フォント: %s"), conf.pgsFontFamily);
        }
        ctx.infoF(_T("WebVTT出力: %s"), conf.webvtt ? _T("有効") : _T("無効"));
        if (conf.webvtt) {
            ctx.infoF(_T("tsreadexパス: %s"), conf.tsreadexPath);
            ctx.infoF(_T("b24tovttパス: %s"), conf.b24tovttPath);
            ctx.infoF(_T("psisiarcパス: %s"), conf.psisiarcPath);
        }
        ctx.infoF(_T("DRCSマッピング: %s"), conf.drcsMapPath);
    }
    dumpInputSettings();
    if (conf.mode == _T("cm")) {
        ctx.infoF(_T("Trim・分割点情報をコピー: %s"), conf.copyTrimAVS ? _T("有効") : _T("無効"));
    }
    ctx.infoF(_T("chapter_exeの解析結果を入力ディレクトリに出力: %s"), conf.outputChapterExe ? _T("有効") : _T("無効"));
}

void ConfigWrapper::CreateTempDir() {
    tmpDir.Initialize();
}

const tchar* ConfigWrapper::decoderToString(DECODER_TYPE decoder) const {
    switch (decoder) {
    case DECODER_QSV: return _T("QSV");
    case DECODER_CUVID: return _T("CUVID");
    default: break;
    }
    return _T("default");
}

const tchar* ConfigWrapper::formatToString(ENUM_FORMAT fmt) const {
    switch (fmt) {
    case FORMAT_MP4: return _T("MP4");
    case FORMAT_MKV: return _T("Matroska");
    case FORMAT_M2TS: return _T("M2TS");
    case FORMAT_TS: return _T("TS");
    case FORMAT_TSREPLACE: return _T("TS (replace)");
    default: break;
    }
    return _T("unknown");
}

tstring ConfigWrapper::regtmp(tstring str) const {
    ctx.registerTmpFile(str);
    return str;
}
