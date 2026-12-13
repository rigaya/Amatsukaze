/**
* Amtasukaze Avisynth Source Plugin
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/

#include <limits>
#include "common.h"
#include "EncoderOptionParser.h"

// name, bitratemode, isfloat, min, max

static const EncoderRCMode RCMODES_X264_X265[] = {
    { "crf",     false, true,  0, 63 },
    { "bitrate", true,  false, 1, std::numeric_limits<int>::max() },
    { 0 }
};
static const EncoderRCMode RCMODES_SVTAV1[] = {
    { "crf", false, false, 1, 63 },
    { "tbr", true,  false, 1, std::numeric_limits<int>::max() },
    { 0 }
};

static const EncoderRCMode RCMODES_QSVENC[] = {
    { "icq",    false, false, 1,  51 },
    { "la-icq", false, false, 1,  51 },
    { "cqp",    false, false, 0, 255 },
    { "vbr",    true,  false, 1, std::numeric_limits<int>::max() },
    { "cbr",    true,  false, 1, std::numeric_limits<int>::max() },
    { "avbr",   true,  false, 1, std::numeric_limits<int>::max() },
    { "la",     true,  false, 1, std::numeric_limits<int>::max() },
    { "la-hrd", true,  false, 1, std::numeric_limits<int>::max() },
    { "vcm",    true,  false, 1, std::numeric_limits<int>::max() },
    { "qvbr",   true,  false, 1, std::numeric_limits<int>::max() },
    { 0 }
};

static const EncoderRCMode RCMODES_NVENC[] = {
    // valueMax: H.264/HEVC=51。AV1は getRCModeValueMax で 63
    { "qvbr",  false, true,  1,  51  },
    { "cqp",   false, false, 0, 255 },
    { "cbr",   true,  false, 1, std::numeric_limits<int>::max() },
    { "cbrhq", true,  false, 1, std::numeric_limits<int>::max() },
    { "vbr",   true,  false, 1, std::numeric_limits<int>::max() },
    { "vbrhq", true,  false, 1, std::numeric_limits<int>::max() },
    { 0 }
};

static const EncoderRCMode RCMODES_VCEENC[] = {
    { "cqp",         false, false, 0, 51 },
    { "qvbr",        false, false, 0, 51 },
    { "qvbr-quality", false, false, 0, 51 },
    { "cbr",         true,  false, 1, std::numeric_limits<int>::max() },
    { "cbrhq",       true,  false, 1, std::numeric_limits<int>::max() },
    { "vbr",         true,  false, 1, std::numeric_limits<int>::max() },
    { "vbrhq",       true,  false, 1, std::numeric_limits<int>::max() },
    { 0 }
};

static constexpr int VCEENC_DEFAULT_CQP[] = { 22, 24, 27 };

static int X264_DEFAULT_CRF = 23;
static int X265_DEFAULT_CRF = 28;
static int SVTAV1_DEFAULT_CRF = 35;
static int QSVENC_DEFAULT_ICQ = 23;
static int NVENC_DEFAULT_QVBR = 25;

static constexpr int NVENC_QVBR_QUALITY_MAX_H264_HEVC = 51;
static constexpr int NVENC_QVBR_QUALITY_MAX_AV1 = 63;

static const EncoderRCMode *encoderRCModes(ENUM_ENCODER encoder) {
    switch (encoder) {
    case ENCODER_QSVENC: return RCMODES_QSVENC;
    case ENCODER_NVENC:  return RCMODES_NVENC;
    case ENCODER_VCEENC: return RCMODES_VCEENC;
    case ENCODER_X264:
    case ENCODER_X262:
    case ENCODER_X265:   return RCMODES_X264_X265;
    case ENCODER_SVTAV1: return RCMODES_SVTAV1;
    default:             return nullptr;
    }
}

const EncoderRCMode *getRCMode(ENUM_ENCODER encoder, const std::string& str) {
    if (str.empty() || str.length() == 0) return nullptr;

    const auto rcmodes = encoderRCModes(encoder);
    if (rcmodes) {
        for (int i = 0; rcmodes[i].name; i++) {
            if (str == std::string(rcmodes[i].name)) {
                return &rcmodes[i];
            }
        }
    }
    return nullptr;
}

int getRCModeValueMax(ENUM_ENCODER encoder, const EncoderRCMode* rcMode, const EncoderOptionInfo& info) {
    if (rcMode == nullptr) {
        return 0;
    }
    if (encoder == ENCODER_NVENC && std::string(rcMode->name) == "qvbr") {
        return (info.format == VS_AV1) ? NVENC_QVBR_QUALITY_MAX_AV1 : NVENC_QVBR_QUALITY_MAX_H264_HEVC;
    }
    if (encoder == ENCODER_VCEENC && std::string(rcMode->name) == "cqp") {
        // VCEEncの基本設定で使うQP上限に合わせる
        if (info.format == VS_AV1) return 255;
        if (info.format == VS_H265 && info.outputDepth > 8) return 63;
    }
    return rcMode->valueMax;
}

std::vector<std::wstring> SplitOptions(const tstring& str) {
    std::wstring wstr = tchar_to_wstring(str);
    std::wregex re(L"(([^\" ]+)|\"([^\"]+)\") *");
    std::wsregex_iterator it(wstr.begin(), wstr.end(), re);
    std::wsregex_iterator end;
    std::vector<std::wstring> argv;
    for (; it != end; it++) {
        if ((*it)[2].matched) {
            argv.push_back((*it)[2].str());
        } else if ((*it)[3].matched) {
            argv.push_back((*it)[3].str());
        }
    }
    return argv;
}

EncoderOptionInfo ParseEncoderOption(ENUM_ENCODER encoder, const tstring& str) {
    EncoderOptionInfo info = EncoderOptionInfo();

    const auto rcmodes = encoderRCModes(encoder);

    auto argv = SplitOptions(str);
    int argc = (int)argv.size();

    //デフォルト値をセット
    info.format = VS_H264;
    info.selectEvery = 1;
    switch (encoder) {
    case ENCODER_X264:
    case ENCODER_X262:
        info.format = encoder == ENCODER_X262 ? VS_MPEG2 : VS_H264;
        info.rcModeValue[0] = X264_DEFAULT_CRF;
        if (rcmodes) info.rcMode = rcmodes[0].name;
        break;
    case ENCODER_X265:
        info.format = VS_H265;
        info.rcModeValue[0] = X265_DEFAULT_CRF;
        if (rcmodes) info.rcMode = rcmodes[0].name;
        break;
    case ENCODER_SVTAV1:
        info.format = VS_AV1;
        info.rcModeValue[0] = SVTAV1_DEFAULT_CRF;
        if (rcmodes) info.rcMode = rcmodes[0].name;
        break;
    case ENCODER_QSVENC:
        info.rcModeValue[0] = QSVENC_DEFAULT_ICQ;
        if (rcmodes) info.rcMode = rcmodes[0].name;
        break;
    case ENCODER_NVENC:
        info.rcModeValue[0] = NVENC_DEFAULT_QVBR;
        if (rcmodes) info.rcMode = rcmodes[0].name;
        break;
    case ENCODER_VCEENC:
        info.rcMode = rcmodes[0].name;
        std::copy(std::begin(VCEENC_DEFAULT_CQP), std::end(VCEENC_DEFAULT_CQP), info.rcModeValue);
        break;
    default: break;
    }

    double qvbr_quality = -1.0;

    for (int i = 0; i < argc; i++) {
        const auto& arg = argv[i];
        const auto& next = (i + 1 < argc) ? argv[i + 1] : L"";
        if (encoder == ENCODER_SVTAV1 && arg == L"--rc") {
            const int rcval = std::stoi(next);
            if (rcval == 0) {
                info.rcMode = "crf";
            } else if (rcval == 1 || rcval == 2) {
                info.rcMode = "tbr";
            }
        } else {
            // argがrcmodesのnameに一致する場合、その要素を取得する
            const EncoderRCMode *argmode = nullptr;
            for (int i = 0; rcmodes && rcmodes[i].name; i++) {
                if (arg == std::wstring(L"--") + char_to_wstring(rcmodes[i].name)) {
                    argmode = &rcmodes[i];
                    break;
                }
            }
            if (argmode) {
                info.rcMode = argmode->name;
                if (std::string(argmode->name) == "cqp") {
                    std::wregex re3(L"([^:]+):([^:]+):([^:]+)");
                    std::wregex re2(L"([^:]+):([^:]+)");
                    std::wsmatch m;
                    if (std::regex_match(next, m, re3)) {
                        info.rcModeValue[0] = std::stoi(m[1].str());
                        info.rcModeValue[1] = std::stoi(m[2].str());
                        info.rcModeValue[2] = std::stoi(m[3].str());
                    } else if (std::regex_match(next, m, re2)) {
                        info.rcModeValue[0] = std::stoi(m[1].str());
                        info.rcModeValue[1] = std::stoi(m[2].str());
                        info.rcModeValue[2] = info.rcModeValue[1];
                    } else {
                        info.rcModeValue[0] = std::stoi(next);
                        info.rcModeValue[1] = info.rcModeValue[0];
                        info.rcModeValue[2] = info.rcModeValue[1];
                    }
                } else {
                    info.rcModeValue[0] = argmode->isFloat ? std::stod(next) : std::stoi(next);
                    info.rcModeValue[1] = info.rcModeValue[2] = 0;
                }
            }
        }
        if (encoder == ENCODER_VCEENC && arg == L"--output-depth") {
            info.outputDepth = std::stoi(next);
        }
        if (encoder == ENCODER_QSVENC || encoder == ENCODER_NVENC || encoder == ENCODER_VCEENC) {
            if (arg == L"--vbr-quality") {
                qvbr_quality = std::stod(next);
            } else if (arg == L"--vpp-deinterlace") {
                if (next == L"normal" || next == L"adaptive") {
                    info.deint = ENCODER_DEINT_30P;
                } else if (next == L"it") {
                    info.deint = ENCODER_DEINT_24P;
                } else if (next == L"bob") {
                    info.deint = ENCODER_DEINT_60P;
                }
            } else if (arg == L"--vpp-afs") {
                bool is24 = false;
                bool timecode = false;
                bool drop = false;
                std::wregex re(L"([^=]+)=([^,]+),?");
                std::wsregex_iterator it(next.begin(), next.end(), re);
                std::wsregex_iterator end;
                std::vector<std::pair<std::wstring, std::wstring>> params;
                for (; it != end; it++) {
                    auto val = (*it)[2].str();
                    std::transform(val.begin(), val.end(), val.begin(), ::tolower);
                    params.emplace_back((*it)[1].str(), val);
                }
                // エンコーダ側と同じく、記述順に関係なくpresetを先に適用してから個別指定で上書きする
                for (const auto& [key, val] : params) {
                    if (key == L"preset") {
                        is24 = (val == L"24fps");
                        drop = (val == L"double" || val == L"anime" ||
                            val == L"cinema" || val == L"min_afterimg" || val == L"24fps");
                    }
                }
                for (const auto& [key, val] : params) {
                    if (key == L"24fps") {
                        is24 = (val == L"1" || val == L"true");
                    } else if (key == L"drop") {
                        drop = (val == L"1" || val == L"true");
                    } else if (key == L"timecode") {
                        timecode = (val == L"1" || val == L"true");
                    }
                }
                if (is24 && !drop) {
                    THROW(ArgumentException,
                        "vpp-afsオプションに誤りがあります。24fps化する場合は間引き(drop)もonにする必要があります");
                }
                if (timecode) {
                    info.deint = ENCODER_DEINT_VFR;
                    info.afsTimecode = true;
                } else {
                    info.deint = is24 ? ENCODER_DEINT_24P : ENCODER_DEINT_30P;
                    info.afsTimecode = false;
                }
            } else if (arg == L"--vpp-select-every") {
                std::wregex re(L"([^=,]+)(=([^,]+))?,?");
                std::wsregex_iterator it(next.begin(), next.end(), re);
                std::wsregex_iterator end;
                std::vector<std::wstring> argv;
                for (; it != end; it++) {
                    auto key = (*it)[1].str();
                    auto val = (*it)[3].str();
                    if (val.length()) {
                        if (key == L"step") {
                            info.selectEvery = std::stoi(val);
                        }
                    } else {
                        info.selectEvery = std::stoi(key);
                    }
                }
            } else if (arg == L"-c" || arg == L"--codec") {
                if (next == L"h264") {
                    info.format = VS_H264;
                } else if (next == L"hevc") {
                    info.format = VS_H265;
                } else if (next == L"mpeg2") {
                    info.format = VS_MPEG2;
                } else if (next == L"av1") {
                    info.format = VS_AV1;
                } else {
                    info.format = VS_UNKNOWN;
                }
            }
        }
    }
    if (encoder == ENCODER_NVENC && info.rcModeValue[0] <= 0.0 && qvbr_quality >= 0.0) {
        info.rcMode = "qvbr";
        info.rcModeValue[0] = qvbr_quality;
    }
    if (encoder == ENCODER_QSVENC || encoder == ENCODER_NVENC || encoder == ENCODER_VCEENC) {
        info.parallel = 0;
        
        // --parallelオプションの解析
        for (int i = 0; i < argc; i++) {
            const auto& arg = argv[i];
            const auto& next = (i + 1 < argc) ? argv[i + 1] : L"";
            
            if (arg == L"--parallel") {
                if (i + 1 >= argc || next[0] == L'-') {
                    // パラメータなしの場合はデフォルト値（0）のまま
                    continue;
                }
                i++; // 次の引数をスキップ
                
                for (const auto &param : split(next, L",")) {
                    auto pos = param.find_first_of(L"=");
                    if (pos != std::wstring::npos) {
                        auto param_arg = param.substr(0, pos);
                        auto param_val = param.substr(pos + 1);
                        std::transform(param_arg.begin(), param_arg.end(), param_arg.begin(), ::tolower);
                        
                        if (param_arg == L"mp") {
                            if (param_val == L"auto") {
                                info.parallel = -1;
                            } else {
                                try {
                                    info.parallel = std::stoi(param_val);
                                } catch (...) {
                                    // エラー時はデフォルト値（0）のまま
                                }
                            }
                            continue;
                        }
                        // 他のパラメータ（id, chunks, chunk-handles, cache）は処理しない
                    } else {
                        // パラメータ名なしの場合
                        if (param == L"auto") {
                            info.parallel = -1;
                        } else {
                            try {
                                info.parallel = std::stoi(param);
                            } catch (...) {
                                // エラー時はデフォルト値（0）のまま
                            }
                        }
                        continue;
                    }
                }
                break; // --parallelオプションが見つかったらループを抜ける
            }
        }
        // Amastukazeからは自動設定が難しいので、とりあえず2並列として処理する
        if (info.parallel < 0) {
            info.parallel = 2;
        }
    }

    return info;
}

extern "C" int ParseEncoderOptionForTest(int encoder, const tchar* options, EncoderOptionInfoForTest* result) {
    if (result == nullptr || options == nullptr) {
        return ENCODER_OPTION_FOR_TEST_INVALID_ARGUMENT;
    }
    *result = {};
    try {
        const auto info = ParseEncoderOption((ENUM_ENCODER)encoder, options);
        if (info.rcMode.size() >= ENCODER_OPTION_FOR_TEST_RC_MODE_LENGTH) {
            return ENCODER_OPTION_FOR_TEST_PARSE_FAILED;
        }
        result->format = info.format;
        result->deint = info.deint;
        result->afsTimecode = info.afsTimecode ? 1 : 0;
        result->selectEvery = info.selectEvery;
        std::copy(info.rcMode.begin(), info.rcMode.end(), result->rcMode);
        std::copy(std::begin(info.rcModeValue), std::end(info.rcModeValue), result->rcModeValue);
        result->parallel = info.parallel;
        return ENCODER_OPTION_FOR_TEST_SUCCESS;
    } catch (...) {
        *result = {};
        return ENCODER_OPTION_FOR_TEST_PARSE_FAILED;
    }
}

void PrintEncoderInfo(AMTContext& ctx, EncoderOptionInfo info) {
    switch (info.deint) {
    case ENCODER_DEINT_NONE:
        ctx.info(_T("エンコーダでのインタレ解除: なし"));
        break;
    case ENCODER_DEINT_24P:
        ctx.info(_T("エンコーダでのインタレ解除: 24fps化"));
        break;
    case ENCODER_DEINT_30P:
        ctx.info(_T("エンコーダでのインタレ解除: 30fps化"));
        break;
    case ENCODER_DEINT_60P:
        ctx.info(_T("エンコーダでのインタレ解除: 60fps化"));
        break;
    case ENCODER_DEINT_VFR:
        ctx.info(_T("エンコーダでのインタレ解除: VFR化"));
        break;
    }
    if (info.selectEvery > 1) {
        ctx.infoF(_T("エンコーダで%dフレームに1フレーム間引く"), info.selectEvery);
    }
}
