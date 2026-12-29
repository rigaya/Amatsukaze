/**
* Amtasukaze Avisynth Source Plugin
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/

#include <future>
#include <atomic>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <iomanip>
#include <limits>
#include <stdexcept>
#include <sstream>
#include <thread>
#include "CMAnalyze.h"
#include "AmatsukazeTestImpl.h"
#include "AMTSource.h"
#include "LogoDecodeThreadPolicy.h"

namespace {

DECODER_TYPE GetLogoAnalysisDecoderType(const DecoderSetting& decoderSetting, const VIDEO_STREAM_FORMAT format) {
    switch (format) {
    case VS_MPEG2: return decoderSetting.mpeg2;
    case VS_H264:  return decoderSetting.h264;
    case VS_H265:  return decoderSetting.hevc;
    default:       return DECODER_DEFAULT;
    }
}

std::vector<int> ParseTrimAVS(const std::string& str) {
    static const std::regex trim(R"(trim\s*\(\s*(\d+)\s*,\s*(\d+)\s*\))", std::regex::icase);
    std::vector<int> trims;
    const std::sregex_iterator end;
    for (auto it = std::sregex_iterator(str.begin(), str.end(), trim); it != end; ++it) {
        const int start = std::stoi((*it)[1].str());
        const int last = std::stoi((*it)[2].str());
        if (last == std::numeric_limits<int>::max()) {
            throw std::out_of_range("Trimの終了フレームが範囲外です");
        }
        trims.push_back(start);
        trims.push_back(last + 1);
    }
    return trims;
}

std::vector<int> ReadGeneratedTrimAVS(const tstring& path, int numFrames) {
    File file(path, _T("r"));
    std::string line;
    // 空行は全カットを表せる。解析の成立はJLS詳細ファイルでも別に確認する。
    if (!file.getline(line)) {
        THROWF(FormatException, "join_logo_scp.exeの出力AVSファイルが不正です: %s", path.c_str());
    }

    std::vector<int> trims;
    try {
        trims = ParseTrimAVS(line);
    } catch (const std::out_of_range&) {
        THROWF(FormatException, "join_logo_scp.exeの出力AVSファイルのフレーム番号が範囲外です: %s", path.c_str());
    }
    int previousEnd = 0;
    for (size_t i = 0; i < trims.size(); i += 2) {
        if (trims[i] < previousEnd || trims[i] >= trims[i + 1] || trims[i + 1] > numFrames) {
            THROWF(FormatException, "join_logo_scp.exeの出力AVSファイルの区間が不正です: %s", path.c_str());
        }
        previousEnd = trims[i + 1];
    }
    return trims;
}

}

extern "C" AMATSUKAZE_API int AutoDetectLogoRect(AMTContext* ctx,
    const tchar* srcpath, int serviceid,
    int divx, int divy, int searchFrames, int blockSize, int threshold,
    int marginX, int marginY, int threadN,
    int* outX, int* outY, int* outW, int* outH, int* outRectDetectFail, int* outLogoAnalyzeFail,
    double* outPass1ScoreMax, double* outPass2ScoreMax, double* outFinalScoreBeforeRescueMax,
    int* outPass2Entered, int* outPass2PrepareSucceeded, int* outPass2CollectSucceeded, int* outPass2RescueFallbackApplied,
    int* outPass2FailBeforeClear, int* outPass2FrameMaskNonZero, int* outPass2AcceptedFrames, int* outPass2SkippedFrames,
    int* outFrameGateRetryAttemptCount, int* outFrameGateRetrySuccessAttempt,
    const tchar* scorePath, const tchar* binaryPath, const tchar* cclPath, const tchar* countPath, const tchar* aPath, const tchar* bPath, const tchar* alphaPath, const tchar* logoYPath, const tchar* consistencyPath, const tchar* fgVarPath, const tchar* bgVarPath, const tchar* transitionPath, const tchar* keepRatePath, const tchar* acceptedPath,
    int detailedDebug,
    logo::LOGO_AUTODETECT_CB cb);

extern "C" AMATSUKAZE_API int ScanLogo(AMTContext* ctx,
    const tchar* srcpath, int serviceid, const tchar* workfile, const tchar* dstpath,
    const tchar* debugpath, int imgx, int imgy, int w, int h, int thy, int numMaxFrames,
    logo::LOGO_ANALYZE_CB cb);

extern "C" AMATSUKAZE_API int ScanLogoWithQualityValidation(AMTContext* ctx,
    const tchar* srcpath, int serviceid, const tchar* workfile, const tchar* dstpath,
    const tchar* debugpath, int imgx, int imgy, int w, int h, int thy, int numMaxFrames,
    logo::LOGO_ANALYZE_CB cb);

CMAnalyze::CMAnalyze(AMTContext& ctx,
    const ConfigWrapper& setting) :
    AMTObject(ctx),
    setting_(setting),
    logoAnalysisDone(false),
    logopath(),
    analysisCacheLogoReuse(),
    analysisCacheLogoCacheAttempted(false),
    analysisCacheLogoCacheHit(false),
    analysisCacheLogoAnalysisAttempted(false),
    logoLoadHashes(),
    selectedLogoLoadHash(),
    logoScanRanges(),
    logoMatchFailKind(LogoMatchFailKind::None),
    logoMatchFailMessage(),
    trims(),
    cmzones(),
    sceneChanges(),
    divs() {}

void CMAnalyze::setLogoMatchFail(const LogoMatchFailKind kind) {
    logoMatchFailKind = kind;
    switch (kind) {
    case LogoMatchFailKind::AutoRect:
        logoMatchFailMessage = _T("ロゴ検出に失敗し、自動ロゴの枠検出も失敗しました");
        break;
    case LogoMatchFailKind::AutoGenerate:
        logoMatchFailMessage = _T("ロゴ検出に失敗し、自動ロゴ生成も失敗しました");
        break;
    case LogoMatchFailKind::AutoRematch:
        logoMatchFailMessage = _T("ロゴ検出に失敗し、自動生成したロゴでもマッチしませんでした");
        break;
    case LogoMatchFailKind::AutoOther:
        logoMatchFailMessage = _T("ロゴ検出に失敗し、自動ロゴ生成中にエラーが発生しました");
        break;
    default:
        logoMatchFailMessage = _T("マッチするロゴが見つかりませんでした");
        break;
    }
}

void CMAnalyze::analyze(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const bool analyzeChapterAndCM) {
    Stopwatch sw;
    const auto avsAnalyzeLogo = makeAVSFile(videoFileIndex, inputFormat, false);
    const auto avsChapterExe  = makeAVSFile(videoFileIndex, inputFormat, true);

    // チャプター・CM解析
    if (analyzeChapterAndCM) {
        ctx.infoF(_T("チャプター・CM解析開始"));
        const bool noLogoInCM = setting_.isNoLogoInCM() || hasLogoOffInJL(setting_);
        if (noLogoInCM) {
            ctx.info(_T("チャプター・CM解析にロゴを使用しません。"));
        } else {
            // JLにLogoOffの記述がない場合は先にロゴ解析を行う
            analyzeLogo(serviceId, videoFileIndex, inputFormat, numFrames, sw, avsAnalyzeLogo);
        }
        // チャプター・CM解析本体
        analyzeChapterCM(serviceId, videoFileIndex, inputFormat, numFrames, sw, avsChapterExe);
    }

    // ロゴ解析 (未実行かつロゴ消しする場合)
    if (!setting_.isNoDelogo()) {
        analyzeLogo(serviceId, videoFileIndex, inputFormat, numFrames, sw, avsAnalyzeLogo);
    }
}

void CMAnalyze::analyzeLogo(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, Stopwatch& sw, const tstring& avspath) {
    if (!logoAnalysisDone
        && (setting_.getLogoPath().size() > 0 || setting_.getEraseLogoPath().size() > 0)) {
        ctx.info(_T("[ロゴ解析]"));
        sw.start();
        logoFrame(serviceId, videoFileIndex, inputFormat, numFrames, avspath);
        ctx.infoF(_T("完了: %.2f秒"), sw.getAndReset());

        ctx.info(_T("[ロゴ解析結果]"));
        if (logopath.size() > 0) {
            ctx.infoF(_T("マッチしたロゴ: %s"), logopath);
            PrintFileAll(setting_.getTmpLogoFramePath(videoFileIndex));
        }
        const auto& eraseLogoPath = setting_.getEraseLogoPath();
        for (int i = 0; i < (int)eraseLogoPath.size(); i++) {
            ctx.infoF(_T("追加ロゴ%d: %s"), i + 1, eraseLogoPath[i]);
            PrintFileAll(setting_.getTmpLogoFramePath(videoFileIndex, i));
        }
        logoAnalysisDone = true;
    }
}

void CMAnalyze::analyzeChapterCM(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, Stopwatch& sw, const tstring& avspath) {
    // チャプター解析
    ctx.info(_T("[無音・シーンチェンジ解析]"));
    sw.start();
    chapterExe(videoFileIndex, inputFormat, avspath);
    ctx.infoF(_T("完了: %.2f秒"), sw.getAndReset());

    ctx.info(_T("[無音・シーンチェンジ解析結果]"));
    PrintFileAll(setting_.getTmpChapterExeOutPath(videoFileIndex));

    // CM推定
    ctx.info(_T("[CM解析]"));
    sw.start();
    joinLogoScp(videoFileIndex, serviceId);
    ctx.infoF(_T("完了: %.2f秒"), sw.getAndReset());

    ctx.info(_T("[CM解析結果 - TrimAVS]"));
    PrintFileAll(setting_.getTmpTrimAVSPath(videoFileIndex));
    ctx.info(_T("[CM解析結果 - 詳細]"));
    PrintFileAll(setting_.getTmpJlsPath(videoFileIndex));

    // AVSファイルからCM区間を読む
    trims = ReadGeneratedTrimAVS(setting_.getTmpTrimAVSPath(videoFileIndex), numFrames);
    ctx.infoF(_T("trimAVS読み込み完了"));

    // シーンチェンジ
    readSceneChanges(videoFileIndex);
    ctx.infoF(_T("シーンチェンジ読み込み完了"));

    // 分割情報
    readDiv(videoFileIndex, numFrames);
    ctx.infoF(_T("分割情報読み込み完了"));
    makeCMZones(numFrames);
    ctx.infoF(_T("CM区間生成完了"));
}

// PMT変更情報からCM追加認識
void CMAnalyze::applyPmtCut(
    int numFrames, const double* rates,
    const std::vector<int>& pidChanges) {
    if (sceneChanges.size() == 0) {
        ctx.info(_T("シーンチェンジ情報がないためPMT変更情報をCM判定に利用できません"));
        return;
    }

    ctx.info(_T("[PMT更新CM認識]"));

    int validStart = 0, validEnd = numFrames;
    std::vector<int> matchedPoints;

    // picChangesに近いsceneChangesを見つける
    for (int i = 1; i < (int)pidChanges.size(); i++) {
        int next = (int)(std::lower_bound(
            sceneChanges.begin(), sceneChanges.end(),
            pidChanges[i]) - sceneChanges.begin());
        int prev = next;
        if (next > 0) {
            prev = next - 1;
        }
        if (next == (int)sceneChanges.size()) {
            next = prev;
        }
        //ctx.infoF("%d,%d,%d,%d,%d", pidChanges[i], next, sceneChanges[next], prev, sceneChanges[prev]);
        int diff = std::abs(pidChanges[i] - sceneChanges[next]);
        if (diff < 30 * 2) { // 次
            matchedPoints.push_back(sceneChanges[next]);
            ctx.infoF(_T("フレーム%dのPMT変更はフレーム%dにシーンチェンジあり"),
                pidChanges[i], sceneChanges[next]);
        } else {
            diff = std::abs(pidChanges[i] - sceneChanges[prev]);
            if (diff < 30 * 2) { // 前
                matchedPoints.push_back(sceneChanges[prev]);
                ctx.infoF(_T("フレーム%dのPMT変更はフレーム%dにシーンチェンジあり"),
                    pidChanges[i], sceneChanges[prev]);
            } else {
                ctx.infoF(_T("フレーム%dのPMT変更は付近にシーンチェンジがないため無視します"), pidChanges[i]);
            }
        }
    }

    // 前後カット部分を算出
    int maxCutFrames0 = (int)(rates[0] * numFrames);
    int maxCutFrames1 = numFrames - (int)(rates[1] * numFrames);
    for (int i = 0; i < (int)matchedPoints.size(); i++) {
        if (matchedPoints[i] < maxCutFrames0) {
            validStart = std::max(validStart, matchedPoints[i]);
        }
        if (matchedPoints[i] > maxCutFrames1) {
            validEnd = std::min(validEnd, matchedPoints[i]);
        }
    }
    ctx.infoF(_T("設定区間: 0-%d %d-%d"), maxCutFrames0, maxCutFrames1, numFrames);
    ctx.infoF(_T("検出CM区間: 0-%d %d-%d"), validStart, validEnd, numFrames);

    // trimsに反映
    auto copy = trims;
    trims.clear();
    for (int i = 0; i < (int)copy.size(); i += 2) {
        auto start = copy[i];
        auto end = copy[i + 1];
        if (end <= validStart) {
            // 開始前
            continue;
        } else if (start <= validStart) {
            // 途中から開始
            start = validStart;
        }
        if (start >= validEnd) {
            // 終了後
            continue;
        } else if (end >= validEnd) {
            // 途中で終了
            end = validEnd;
        }
        trims.push_back(start);
        trims.push_back(end);
    }

    // cmzonesに反映
    makeCMZones(numFrames);
    ctx.infoF(_T("CM区間反映完了"));
}

void CMAnalyze::inputTrimAVS(int numFrames, const tstring& trimavsPath) {
    ctx.infoF(_T("[Trim情報入力]: %s"), trimavsPath.c_str());
    PrintFileAll(trimavsPath);

    // AVSファイルからCM区間を読む
    File file(trimavsPath, _T("r"));
    std::string str;
    if (!file.getline(str)) {
        THROW(FormatException, "TrimAVSファイルが読めません");
    }
    trims = ParseTrimAVS(str);

    // cmzonesに反映
    makeCMZones(numFrames);
}

void CMAnalyze::inputDivFile(int numFrames, const tstring& divFilePath) {
    divs.clear();

    // 分割点なしの場合も再開情報に残った古い分割点を消す
    if (!File::exists(divFilePath)) {
        ctx.infoF(_T("[分割点情報入力]: ファイルなし (%s)"), divFilePath.c_str());
        divs.push_back(0);
        divs.push_back(numFrames);
        return;
    }

    ctx.infoF(_T("[分割点情報入力]: %s"), divFilePath.c_str());
    PrintFileAll(divFilePath);

    File file(divFilePath, _T("r"));
    std::string str;
    std::regex re("^\\s*([0-9]+)\\s*$");
    std::regex blankRe("^\\s*$");
    std::smatch match;
    int lineNumber = 0;
    while (file.getline(str)) {
        lineNumber++;
        if (std::regex_match(str, blankRe)) {
            continue;
        }
        if (!std::regex_match(str, match, re)) {
            THROWF(FormatException, "分割点ファイルの%d行目が整数ではありません: %s", lineNumber, str.c_str());
        }

        int point;
        try {
            point = std::stoi(match[1].str());
        } catch (const std::exception&) {
            THROWF(FormatException, "分割点ファイルの%d行目が整数の範囲外です: %s", lineNumber, str.c_str());
        }
        // JLSの出力をそのまま利用したファイルでは先頭・終端が含まれることがある
        if (point == 0 || point == numFrames) {
            continue;
        }
        if (point < 0 || point > numFrames) {
            THROWF(FormatException, "分割点ファイルの%d行目が映像の範囲外です: %d", lineNumber, point);
        }
        divs.push_back(point);
    }

    std::sort(divs.begin(), divs.end());
    divs.erase(std::unique(divs.begin(), divs.end()), divs.end());
    divs.insert(divs.begin(), 0);
    divs.push_back(numFrames);
}

void CMAnalyze::restore(const tstring& logoPath, const std::vector<int>& trims, const std::vector<int>& divs, const int numFrames) {
    if (trims.size() % 2 != 0) {
        THROW(FormatException, "再開情報のTrim区間数が不正です");
    }
    for (int i = 0; i < (int)trims.size(); i += 2) {
        if (trims[i] < 0 || trims[i + 1] < trims[i] || trims[i + 1] > numFrames) {
            THROW(FormatException, "再開情報のTrim区間が不正です");
        }
    }
    logopath = logoPath;
    this->trims = trims;
    this->divs = divs;
    sceneChanges.clear();
    cmzones.clear();
    // trimsが空のままmakeCMZonesを呼ぶと全編CM扱いのゾーンができてしまうため、
    // CM解析結果があるときだけ再構築する
    if (this->trims.size() > 0) {
        makeCMZones(numFrames);
    }
}

CMAnalyze::MySubProcess::MySubProcess(const tstring& args, File* out, File* err)
    : EventBaseSubProcess(args)
    , out(out)
    , err(err) {}

void CMAnalyze::MySubProcess::onOut(bool isErr, MemoryChunk mc) {
    // これはマルチスレッドで呼ばれるの注意
    File* dst = isErr ? err : out;
    if (dst != nullptr) {
        dst->write(mc);
    }
    // stderrは解析用に保存する場合も従来どおり実行ログへ表示する
    if (dst == nullptr || isErr) {
        fwrite(mc.data, mc.length, 1, SUBPROC_OUT);
        fflush(SUBPROC_OUT);
    }
}

tstring CMAnalyze::makeAVSFile(int videoFileIndex, const VideoFormat& inputFormat, const bool forChapterExe) {
    StringBuilder sb;

    // オートロードプラグインのロードに失敗すると動作しなくなるのでそれを回避
    sb.append("ClearAutoloadDirs()\n");

    sb.append("LoadPlugin(\"%s\")\n", GetModulePath());
    sb.append("AMTSource(\"%s\")\n", setting_.getTmpAMTSourcePath(videoFileIndex));
    sb.append("Prefetch(1)\n");
    // chapter_exeは8bitしか受け付けない
    if (inputFormat.format != VS_MPEG2 && forChapterExe) {
        sb.append("ConvertBits(8)\n");
        sb.append("ConvertToYV12()\n");
        if (inputFormat.width > 1920 && inputFormat.height > 1080) {
            sb.append("BilinearResize(1920, 1080)\n");
        }
    }
    const tstring avspath = (forChapterExe) ? setting_.getTmpSourceAVS8bitPath(videoFileIndex) : setting_.getTmpSourceAVSPath(videoFileIndex);
    File file(avspath, _T("w"));
    file.write(sb.getMC());
    ctx.infoF(_T("AVSファイル作成完了: %s"), avspath.c_str());
    return avspath;
}

std::string CMAnalyze::makePreamble() {
    StringBuilder sb;
    // システムのプラグインフォルダを無効化
    if (setting_.isSystemAvsPlugin() == false) {
        sb.append("ClearAutoloadDirs()\n");
    }
    // Amatsukaze用オートロードフォルダを追加
    sb.append("AddAutoloadDir(\"%s/plugins64\")\n", GetModuleDirectory());
    return sb.str();
}

int CMAnalyze::getPreferredThreads(const int processorCount) const {
    return logo::GetPreferredLogoDecoderCount(processorCount);
}

void CMAnalyze::logoFrame(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const tstring& avspath) {
    analysisCacheLogoAnalysisAttempted = true;
    const auto& logoPath = setting_.getLogoPath();
    const auto& eraseLogoPath = setting_.getEraseLogoPath();

    logoScanRanges.clear();
    if (!trims.empty() && (trims.size() % 2) == 0) {
        for (size_t index = 0; index < trims.size(); index += 2) {
            const int32_t start = std::max(0, trims[index]);
            const int32_t endExclusive = std::min(numFrames, trims[index + 1]);
            if (start < endExclusive) {
                logoScanRanges.push_back({ start, endExclusive });
            }
        }
        if (logoScanRanges.empty()) {
            // LogoFrameは有効範囲が空なら全映像を走査する。
            logoScanRanges.clear();
        }
    }

    std::vector<tstring> allLogoPath = logoPath;
    allLogoPath.insert(allLogoPath.end(), eraseLogoPath.begin(), eraseLogoPath.end());
    const bool captureLogoHashes = !setting_.getAnalysisCachePath().empty() && eraseLogoPath.empty();
    const bool deferLogoPreparation = captureLogoHashes && analysisCacheLogoReuse.hasCachedCandidateData;
    logo::LogoFrame logof(ctx, allLogoPath, 0.35f, captureLogoHashes, deferLogoPreparation);
    logoLoadHashes = logof.getLoadedHashes();
    selectedLogoLoadHash = {};

    if (captureLogoHashes && analysisCacheLogoReuse.hasCachedCandidateData) {
        analysisCacheLogoCacheAttempted = true;
        tstring missReason;
        auto setMiss = [&](const TCHAR* reason) {
            if (missReason.empty()) missReason = reason;
        };
        if (!analysisCacheLogoReuse.hasSelectedLogo) {
            setMiss(_T("保存結果に選択済みロゴがありません"));
        } else if (analysisCacheLogoReuse.selectedLogoPath.empty()
            || analysisCacheLogoReuse.logoFrameBytes.empty()) {
            setMiss(_T("保存済みロゴパスまたはLogoFrameがありません"));
        } else if (analysisCacheLogoReuse.scanRanges != logoScanRanges) {
            setMiss(_T("実際のロゴ走査範囲が一致しません"));
        } else if (analysisCacheLogoReuse.detectionLogoHashes.size() != logoPath.size()
            || analysisCacheLogoReuse.eraseLogoHashes.size() != eraseLogoPath.size()
            || logoLoadHashes.size() != allLogoPath.size()) {
            setMiss(_T("ロゴ候補数が一致しません"));
        }
        if (missReason.empty()) {
            for (size_t index = 0; index < allLogoPath.size(); index++) {
                const auto& actual = logoLoadHashes[index];
                const auto& expected = index < logoPath.size()
                    ? analysisCacheLogoReuse.detectionLogoHashes[index]
                    : analysisCacheLogoReuse.eraseLogoHashes[index - logoPath.size()];
                if (!actual.available) {
                    setMiss(_T("現在のロゴ候補をLogoData::Loadで読み込めません"));
                    break;
                }
                if (actual.sha256 != expected) {
                    setMiss(_T("ロゴ候補のSHA-256が一致しません"));
                    break;
                }
            }
        }
        if (missReason.empty()) {
            try {
                logo::LogoLoadHash selectedHash = {};
                bool selectedHashLoaded = false;
                const auto selectedFilename = PathGetFilename(analysisCacheLogoReuse.selectedLogoPath);
                // 責務: 設定済みロゴ候補のhashを再利用し、選択ロゴの重複読込を避ける。
                for (size_t index = 0; index < logoPath.size(); index++) {
                    if (PathGetFilename(logoPath[index]) == selectedFilename) {
                        selectedHash = logoLoadHashes[index];
                        selectedHashLoaded = true;
                        break;
                    }
                }
                if (!selectedHashLoaded) {
                    logo::LogoHeader selectedHeader;
                    const auto selectedData = logo::LogoData::Load(
                        analysisCacheLogoReuse.selectedLogoPath, &selectedHeader, &selectedHash);
                    (void)selectedData;
                }
                if (!selectedHash.available) {
                    setMiss(_T("選択済みロゴのSHA-256を取得できません"));
                } else if (selectedHash.sha256 != analysisCacheLogoReuse.selectedLogoHash) {
                    setMiss(_T("選択済みロゴのSHA-256が一致しません"));
                } else {
                    File cachedLogoFrame(setting_.getTmpLogoFramePath(videoFileIndex), _T("wb"));
                    cachedLogoFrame.write(MemoryChunk(
                        const_cast<uint8_t*>(analysisCacheLogoReuse.logoFrameBytes.data()),
                        analysisCacheLogoReuse.logoFrameBytes.size()));
                    cachedLogoFrame.flush();
                    logopath = analysisCacheLogoReuse.selectedLogoPath;
                    selectedLogoLoadHash = selectedHash;
                    analysisCacheLogoCacheHit = true;
                    logoAnalysisDone = true;
                    ctx.infoF(_T("[解析キャッシュ再利用] 映像%d: hit (選択済みロゴとLogoFrame、SHA-256、走査範囲が一致)"),
                        videoFileIndex + 1);
                    return;
                }
            } catch (const Exception& e) {
                rgy_file_remove(setting_.getTmpLogoFramePath(videoFileIndex).c_str());
                missReason = StringFormat(_T("保存済み選択ロゴを読み込めません: %s"), e.message());
            } catch (const std::exception& e) {
                rgy_file_remove(setting_.getTmpLogoFramePath(videoFileIndex).c_str());
                missReason = StringFormat(_T("保存済み選択ロゴを読み込めません: %s"), char_to_tstring(e.what()).c_str());
            }
        }
        ctx.infoF(_T("[解析キャッシュ再利用] 映像%d: miss (%s)。通常のロゴ解析を実行します"),
            videoFileIndex + 1, missReason.c_str());
    }
    logof.prepareLogoData();

    if (trims.size() > 0 && (trims.size() % 2) == 0) {
        ctx.infoF(_T("解析範囲"));
        for (int i = 0; i < (int)trims.size() / 2; i++) {
            ctx.infoF(_T(" %6d-%6d"), trims[2 * i], trims[2 * i + 1]);
        }
    }
    int duration = 0;
    std::atomic<int> startThreads = 0;
    const int processorCount = setting_.getNumParallelLogoAnalysis() > 0 ? setting_.getNumParallelLogoAnalysis() : GetProcessorCount();
    const int preferredThreads = (setting_.isParallelLogoAnalysis()) ? getPreferredThreads(processorCount) : 1;
    const int minFramesPerThread = 600;
    const int totalThreads = (setting_.isParallelLogoAnalysis()) ? std::max(1, std::min(processorCount, std::min(preferredThreads, (numFrames + minFramesPerThread/2) / minFramesPerThread))) : 1;
    const int decodeThreads = std::max(1, std::min(totalThreads > 1 ? 8 : ((inputFormat.height > 1080) ? 16 : 8), processorCount / totalThreads));
    const bool hardwareDecoder = GetLogoAnalysisDecoderType(setting_.getDecoderSetting(), inputFormat.format) != DECODER_DEFAULT;
    const bool useDirectLogoAnalysis = setting_.isDirectLogoAnalysis() && !hardwareDecoder;
    if (setting_.isDirectLogoAnalysis() && hardwareDecoder) {
        ctx.info(_T("AVFrame直接ロゴ解析はCPUデコード専用のため、AviSynth経路へフォールバックします"));
    }
    ctx.infoF(_T("ロゴ解析 %d並列 x デコード%dスレッド (%s)"), totalThreads, decodeThreads,
        useDirectLogoAnalysis ? _T("AVFrame直接") : _T("AviSynth"));

    std::vector<std::future<std::pair<int, std::string>>> logoScanThreads;
    for (int ith = 0; ith < totalThreads; ith++) {
        logoScanThreads.push_back(std::async(std::launch::async, [&](const int threadID) {
            try {
                ScriptEnvironmentPointer env = make_unique_ptr(CreateScriptEnvironment2());
                if (useDirectLogoAnalysis) {
                    auto source = av::LoadAMTSourceDirect(ctx, setting_.getTmpAMTSourcePath(videoFileIndex), decodeThreads, env.get());
                    const auto vi = source->GetVideoInfo();
                    if (threadID == 0) {
                        logof.setClipInfo(vi);
                        duration = (vi.fps_numerator > 0) ? std::max((int)((int64_t)vi.num_frames * (int64_t)vi.fps_denominator / (int64_t)vi.fps_numerator), 1) : 1;
                    }
                    startThreads++;
                    logof.scanFramesDirect(*source, trims, threadID, totalThreads, env.get());
                } else {
                    AVSValue result;
                    env->Invoke("Eval", AVSValue(makePreamble().c_str()));
                    env->LoadPlugin(tchar_to_string(GetModulePath()).c_str(), true, &result);
                    const auto amtsourcePath = tchar_to_string(setting_.getTmpAMTSourcePath(videoFileIndex));
                    AVSValue up_args[4] = { amtsourcePath.c_str(), "", false, decodeThreads };
                    PClip clip = env->Invoke("AMTSource", AVSValue(up_args, _countof(up_args))).AsClip();
                    const auto vi = clip->GetVideoInfo();
                    if (threadID == 0) {
                        logof.setClipInfo(clip);
                        duration = (vi.fps_numerator > 0) ? std::max((int)((int64_t)vi.num_frames * (int64_t)vi.fps_denominator / (int64_t)vi.fps_numerator), 1) : 1;
                    }
                    startThreads++;
                    logof.scanFrames(clip, trims, threadID, totalThreads, env.get());
                }
            } catch (const AvisynthError& avserror) {
                return std::pair<int, std::string>{ 1, avserror.msg };
            } catch (const Exception& e) {
                return std::pair<int, std::string>{ 1, tchar_to_string(e.message()) };
            } catch (const std::exception& e) {
                return std::pair<int, std::string>{ 1, e.what() };
            } catch (...) {
                return std::pair<int, std::string>{ 1, "unknown exception" };
            }
            return std::pair<int, std::string>{ 0, "" };
        }, ith));
        const auto waitStart = std::chrono::steady_clock::now();
        while (startThreads.load() <= ith) {
            if (logoScanThreads[ith].wait_for(std::chrono::milliseconds(0)) == std::future_status::ready) {
                break;
            }
            if (std::chrono::steady_clock::now() - waitStart > std::chrono::seconds(60)) {
                THROWF(AviSynthException, "logo scan #%d: timeout waiting for clip info", ith);
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
        // thread が startThreads を設定せずに終了した場合はここでエラーを回収して中断する
        if (startThreads.load() <= ith
            && logoScanThreads[ith].wait_for(std::chrono::milliseconds(0)) == std::future_status::ready) {
            const auto& result = logoScanThreads[ith].get();
            if (result.first != 0) {
                THROWF(AviSynthException, "logo scan #%d: %s", ith, result.second.c_str());
            }
            THROWF(AviSynthException, "logo scan #%d: clip info was not initialized", ith);
        }
    }
    for (size_t ith = 0; ith < logoScanThreads.size(); ith++) {
        const auto& result = logoScanThreads[ith].get();
        if (result.first != 0) {
            THROWF(AviSynthException, "logo scan #%d: %s", ith, result.second.c_str());
        }
    }

    if (logoPath.size() > 0) {
#if 0
        logof.dumpResult(setting_.getTmpLogoFramePath(videoFileIndex));
#endif
        logof.selectLogo(trims, (int)logoPath.size());
        logof.writeResult(setting_.getTmpLogoFramePath(videoFileIndex));

        float threshold = setting_.isLooseLogoDetection() ? 0.03f : (duration <= 60 * 7) ? 0.03f : 0.1f;
        if (logof.getLogoRatio() < threshold) {
            ctx.info(_T("この区間はマッチするロゴはありませんでした"));
            if (setting_.isAutoLogoDetectEnabled()) {
                ctx.info(_T("[自動ロゴ検出] 自動ロゴ検出を試行します"));
                if (tryAutoDetectAndRetryLogo(serviceId, videoFileIndex, inputFormat, numFrames, avspath)) {
                    ctx.info(_T("[自動ロゴ検出] 自動検出ロゴでのマッチに成功しました"));
                } else {
                    ctx.infoF(_T("[自動ロゴ検出] %s"), logoMatchFailMessage.c_str());
                }
            } else {
                setLogoMatchFail(LogoMatchFailKind::Registered);
            }
        } else {
            logopath = setting_.getLogoPath()[logof.getBestLogo()];
            const int selectedIndex = logof.getBestLogo();
            if (selectedIndex >= 0 && static_cast<size_t>(selectedIndex) < logoLoadHashes.size()) {
                selectedLogoLoadHash = logoLoadHashes[selectedIndex];
            }
            ctx.infoF(_T("選択したロゴ: %s (一致率: %.2f)"), logopath.c_str(), logof.getLogoRatio());
        }
    }

    for (int i = 0; i < (int)eraseLogoPath.size(); i++) {
        logof.writeResult(setting_.getTmpLogoFramePath(videoFileIndex, i), (int)logoPath.size() + i);
    }
}

bool CMAnalyze::tryAutoDetectAndRetryLogo(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const tstring& avspath) {
    const auto workfile = setting_.getTmpDir() + StringFormat(_T("/auto_logo_work_%d.dat"), videoFileIndex);
    const auto tmpLogoPath = setting_.getTmpDir() + StringFormat(_T("/auto_logo_%d.tmp.lgd"), videoFileIndex);
    auto cleanup = [&]() {
        removeT(workfile.c_str());
        removeT(tmpLogoPath.c_str());
    };

    try {
        const auto srcpath = setting_.getSrcFilePath();
        // -s 省略時も本処理と同じサービスで入力を開き直すよう、実際に選ばれたサービスIDを使う
        // (設定値は省略時 -1 のままで、映像ストリームが見つからず検出に失敗していた)
        const int autoDetectThreadN = std::min(std::max(std::max(1, GetProcessorCount()) - 2, 1), 16);

        ctx.infoF(_T("[自動ロゴ検出] ロゴ枠検出を開始します (%dスレッド)"), autoDetectThreadN);
        int rectX = 0, rectY = 0, rectW = 0, rectH = 0;
        int rectDetectFail = 0, logoAnalyzeFail = 0;
        auto autoDetectCb = [](int, float, float, int, int) -> bool { return true; };
        const int ret = AutoDetectLogoRect(&ctx, srcpath.c_str(), serviceId,
            setting_.getAutoLogoDetectDivX(), setting_.getAutoLogoDetectDivY(),
            setting_.getAutoLogoDetectSearchFrames(), setting_.getAutoLogoDetectBlockSize(),
            setting_.getAutoLogoDetectThreshold(),
            setting_.getAutoLogoDetectMarginX(), setting_.getAutoLogoDetectMarginY(),
            autoDetectThreadN,
            &rectX, &rectY, &rectW, &rectH, &rectDetectFail, &logoAnalyzeFail,
            nullptr, nullptr, nullptr,
            nullptr, nullptr, nullptr, nullptr,
            nullptr, nullptr, nullptr, nullptr,
            nullptr, nullptr,
            nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr,
            0,
            autoDetectCb);
        if (!ret || rectW <= 0 || rectH <= 0) {
            ctx.infoF(_T("[自動ロゴ検出] ロゴ枠検出に失敗しました (rectDetectFail=%d, logoAnalyzeFail=%d)"), rectDetectFail, logoAnalyzeFail);
            setLogoMatchFail(LogoMatchFailKind::AutoRect);
            return false;
        }
        ctx.infoF(_T("[自動ロゴ検出] ロゴ枠検出完了: (%d, %d, %d, %d)"), rectX, rectY, rectW, rectH);

        const int imgx = (rectX / 2) * 2;
        const int imgy = (rectY / 2) * 2;
        const int logoW = ((rectW + 1) / 2) * 2;
        const int logoH = ((rectH + 1) / 2) * 2;

        ctx.info(_T("[自動ロゴ検出] ロゴ生成を開始します"));
        auto scanLogoCb = [](float, int, int, int) -> bool { return true; };
        if (!ScanLogoWithQualityValidation(&ctx, srcpath.c_str(), serviceId,
            workfile.c_str(), tmpLogoPath.c_str(), nullptr,
            imgx, imgy, logoW, logoH,
            setting_.getAutoLogoDetectThreshold(),
            setting_.getAutoLogoDetectSearchFrames(),
            scanLogoCb)) {
            const auto detail = char_to_tstring(ctx.getError(), CP_UTF8);
            if (detail.empty()) {
                ctx.info(_T("[自動ロゴ検出] ロゴ生成に失敗しました"));
            } else {
                ctx.infoF(_T("[自動ロゴ検出] ロゴ生成に失敗しました: %s"), detail.c_str());
            }
            setLogoMatchFail(LogoMatchFailKind::AutoGenerate);
            cleanup();
            return false;
        }
        ctx.info(_T("[自動ロゴ検出] ロゴ生成完了"));

        ctx.info(_T("[自動ロゴ検出] 仮ロゴで再解析を開始します"));
        std::vector<tstring> autoLogoPathVec = { tmpLogoPath };
        const bool captureLogoHashes = !setting_.getAnalysisCachePath().empty()
            && setting_.getEraseLogoPath().empty();
        logo::LogoFrame autoLogof(ctx, autoLogoPathVec, 0.35f, captureLogoHashes);

        int duration = 0;
        std::atomic<int> startThreads = 0;
        const int processorCount = setting_.getNumParallelLogoAnalysis() > 0 ? setting_.getNumParallelLogoAnalysis() : GetProcessorCount();
        const int preferredThreads = (setting_.isParallelLogoAnalysis()) ? getPreferredThreads(processorCount) : 1;
        const int minFramesPerThread = 600;
        const int totalThreads = (setting_.isParallelLogoAnalysis()) ? std::max(1, std::min(processorCount, std::min(preferredThreads, (numFrames + minFramesPerThread / 2) / minFramesPerThread))) : 1;
        const int decodeThreads = std::max(1, std::min(totalThreads > 1 ? 8 : ((inputFormat.height > 1080) ? 16 : 8), processorCount / totalThreads));
        const bool hardwareDecoder = GetLogoAnalysisDecoderType(setting_.getDecoderSetting(), inputFormat.format) != DECODER_DEFAULT;
        const bool useDirectLogoAnalysis = setting_.isDirectLogoAnalysis() && !hardwareDecoder;
        ctx.infoF(_T("[自動ロゴ検出] 再解析 %d並列 x デコード%dスレッド (%s)"), totalThreads, decodeThreads,
            useDirectLogoAnalysis ? _T("AVFrame直接") : _T("AviSynth"));

        std::vector<std::future<std::pair<int, std::string>>> logoScanThreads;
        for (int ith = 0; ith < totalThreads; ith++) {
            logoScanThreads.push_back(std::async(std::launch::async, [&](const int threadID) {
                try {
                    ScriptEnvironmentPointer env = make_unique_ptr(CreateScriptEnvironment2());
                    if (useDirectLogoAnalysis) {
                        auto source = av::LoadAMTSourceDirect(ctx, setting_.getTmpAMTSourcePath(videoFileIndex), decodeThreads, env.get());
                        const auto vi = source->GetVideoInfo();
                        if (threadID == 0) {
                            autoLogof.setClipInfo(vi);
                            duration = (vi.fps_numerator > 0) ? std::max((int)((int64_t)vi.num_frames * (int64_t)vi.fps_denominator / (int64_t)vi.fps_numerator), 1) : 1;
                        }
                        startThreads++;
                        autoLogof.scanFramesDirect(*source, trims, threadID, totalThreads, env.get());
                    } else {
                        AVSValue result;
                        env->Invoke("Eval", AVSValue(makePreamble().c_str()));
                        env->LoadPlugin(tchar_to_string(GetModulePath()).c_str(), true, &result);
                        const auto amtsourcePath = tchar_to_string(setting_.getTmpAMTSourcePath(videoFileIndex));
                        AVSValue up_args[4] = { amtsourcePath.c_str(), "", false, decodeThreads };
                        PClip clip = env->Invoke("AMTSource", AVSValue(up_args, _countof(up_args))).AsClip();
                        const auto vi = clip->GetVideoInfo();
                        if (threadID == 0) {
                            autoLogof.setClipInfo(clip);
                            duration = (vi.fps_numerator > 0) ? std::max((int)((int64_t)vi.num_frames * (int64_t)vi.fps_denominator / (int64_t)vi.fps_numerator), 1) : 1;
                        }
                        startThreads++;
                        autoLogof.scanFrames(clip, trims, threadID, totalThreads, env.get());
                    }
                } catch (const AvisynthError& avserror) {
                    return std::pair<int, std::string>{ 1, avserror.msg };
                } catch (const Exception& e) {
                    return std::pair<int, std::string>{ 1, tchar_to_string(e.message()) };
                } catch (const std::exception& e) {
                    return std::pair<int, std::string>{ 1, e.what() };
                } catch (...) {
                    return std::pair<int, std::string>{ 1, "unknown exception" };
                }
                return std::pair<int, std::string>{ 0, "" };
            }, ith));
            const auto waitStart = std::chrono::steady_clock::now();
            while (startThreads.load() <= ith) {
                if (logoScanThreads[ith].wait_for(std::chrono::milliseconds(0)) == std::future_status::ready) {
                    break;
                }
                if (std::chrono::steady_clock::now() - waitStart > std::chrono::seconds(60)) {
                    ctx.infoF(_T("[自動ロゴ検出] logo scan #%d: タイムアウト"), ith);
                    setLogoMatchFail(LogoMatchFailKind::AutoOther);
                    cleanup();
                    return false;
                }
                std::this_thread::sleep_for(std::chrono::milliseconds(1));
            }
            if (startThreads.load() <= ith
                && logoScanThreads[ith].wait_for(std::chrono::milliseconds(0)) == std::future_status::ready) {
                const auto& scanResult = logoScanThreads[ith].get();
                if (scanResult.first != 0) {
                    ctx.infoF(_T("[自動ロゴ検出] logo scan #%d: %s"), ith, char_to_tstring(scanResult.second));
                    setLogoMatchFail(LogoMatchFailKind::AutoOther);
                    cleanup();
                    return false;
                }
            }
        }
        for (size_t ith = 0; ith < logoScanThreads.size(); ith++) {
            const auto& scanResult = logoScanThreads[ith].get();
            if (scanResult.first != 0) {
                ctx.infoF(_T("[自動ロゴ検出] logo scan #%d: %s"), (int)ith, char_to_tstring(scanResult.second));
                setLogoMatchFail(LogoMatchFailKind::AutoOther);
                cleanup();
                return false;
            }
        }

        autoLogof.selectLogo(trims, 1);
        const float retryThreshold = setting_.isLooseLogoDetection() ? 0.03f : (duration <= 60 * 7) ? 0.03f : 0.1f;
        if (autoLogof.getLogoRatio() < retryThreshold) {
            ctx.infoF(_T("[自動ロゴ検出] 仮ロゴでもマッチしませんでした (ratio=%.4f, threshold=%.4f)"), autoLogof.getLogoRatio(), retryThreshold);
            setLogoMatchFail(LogoMatchFailKind::AutoRematch);
            cleanup();
            return false;
        }
        ctx.infoF(_T("[自動ロゴ検出] 仮ロゴでマッチ成功 (ratio=%.4f)"), autoLogof.getLogoRatio());

        const auto logoDir = pathGetDirectory(setting_.getLogoPath()[0]);
        const auto now = std::chrono::system_clock::now();
        const auto nowTimeT = std::chrono::system_clock::to_time_t(now);
        std::tm localTm{};
#if defined(_WIN32) || defined(_WIN64)
        localtime_s(&localTm, &nowTimeT);
#else
        localtime_r(&nowTimeT, &localTm);
#endif
        std::ostringstream oss;
        oss << std::put_time(&localTm, "%Y%m%d_%H%M%S");
        const auto tTimestamp = char_to_tstring(oss.str());
        const auto savedLogoPath = logoDir + StringFormat(_T("/SID%d-auto-%" PRITSTR ".lgd"), serviceId, tTimestamp.c_str());

        File::copy(tmpLogoPath, savedLogoPath);
        ctx.infoF(_T("[自動ロゴ検出] ロゴファイルを保存しました: %s"), savedLogoPath.c_str());

        autoLogof.writeResult(setting_.getTmpLogoFramePath(videoFileIndex));
        logopath = savedLogoPath;
        if (!autoLogof.getLoadedHashes().empty()) {
            selectedLogoLoadHash = autoLogof.getLoadedHashes().front();
        }
        cleanup();
        return true;
    } catch (const Exception& e) {
        ctx.infoF(_T("[自動ロゴ検出] 例外が発生しました: %s"), e.message());
        setLogoMatchFail(LogoMatchFailKind::AutoOther);
        cleanup();
        return false;
    } catch (const std::exception& e) {
        ctx.infoF(_T("[自動ロゴ検出] 例外が発生しました: %s"), char_to_tstring(e.what()));
        setLogoMatchFail(LogoMatchFailKind::AutoOther);
        cleanup();
        return false;
    } catch (...) {
        ctx.info(_T("[自動ロゴ検出] 不明な例外が発生しました"));
        setLogoMatchFail(LogoMatchFailKind::AutoOther);
        cleanup();
        return false;
    }
}

tstring CMAnalyze::MakeChapterExeArgs(int videoFileIndex, const VideoFormat& inputFormat, const tstring& avspath) {
    const bool is60fps = (int)(inputFormat.frameRateNum / (double)inputFormat.frameRateDenom + 0.5) >= 60;
    return StringFormat(_T("\"%s\"%s -v \"%s\" -o \"%s\" %s"),
        setting_.getChapterExePath(),
        (is60fps) ? _T(" -s 20") : _T(""), // デフォルトが30fpsのときに-s 10相当なので60fpsの場合は20にする
        pathToOS(avspath),
        pathToOS(setting_.getTmpChapterExePath(videoFileIndex)),
        setting_.getChapterExeOptions());
}

void CMAnalyze::chapterExe(int videoFileIndex, const VideoFormat& inputFormat, const tstring& avspath) {
    File stdoutf(setting_.getTmpChapterExeOutPath(videoFileIndex), _T("wb"));
    File stderrf(setting_.getTmpChapterExeErrPath(videoFileIndex), _T("wb"));
    auto args = MakeChapterExeArgs(videoFileIndex, inputFormat, avspath);
    ctx.infoF(_T("%s"), args);
    MySubProcess process(args, &stdoutf, &stderrf);
    process.start();
    int exitCode = process.join();
    if (exitCode != 0) {
        THROWF(FormatException, "ChapterExeがエラーコード(%d)を返しました", exitCode);
    }
    // 設定が有効な場合は、解析結果を入力TSと同じディレクトリに出力する。
    // 出力先への書き込みに失敗してもエンコード自体は止めない。
    if (setting_.isOutputChapterExeEnabled()) {
        const auto srcPath = setting_.getTmpChapterExePath(videoFileIndex);
        const auto dstPath = setting_.getChapterExeOutputPath(videoFileIndex);
        if (!rgy_file_copy(srcPath, dstPath, true)) {
            ctx.warnF(_T("[chapter_exe結果出力] コピーに失敗しました: %s -> %s"),
                srcPath.c_str(), dstPath.c_str());
        } else {
            ctx.infoF(_T("[chapter_exe結果出力] 出力しました: %s"), dstPath.c_str());
        }
    }
}

tstring CMAnalyze::MakeJoinLogoScpArgs(int videoFileIndex) {
    StringBuilderT sb;
    sb.append(_T("\"%s\""), setting_.getJoinLogoScpPath());
    // 責務: JLのLogoOff判定後、選択済みロゴがある場合だけCM判定へ渡す。
    if (logopath.size() > 0) {
        sb.append(_T(" -inlogo \"%s\""), pathToOS(setting_.getTmpLogoFramePath(videoFileIndex)));
    }
    sb.append(_T(" -inscp \"%s\" -incmd \"%s\" -o \"%s\" -oscp \"%s\" -odiv \"%s\" %s"),
        pathToOS(setting_.getTmpChapterExePath(videoFileIndex)),
        pathToOS(setting_.getJoinLogoScpCmdPath()),
        pathToOS(setting_.getTmpTrimAVSPath(videoFileIndex)),
        pathToOS(setting_.getTmpJlsPath(videoFileIndex)),
        pathToOS(setting_.getTmpDivPath(videoFileIndex)),
        setting_.getJoinLogoScpOptions());
    return sb.str();
}

void CMAnalyze::joinLogoScp(int videoFileIndex, int serviceId) {
    auto args = MakeJoinLogoScpArgs(videoFileIndex);
    ctx.infoF(_T("%s"), args);
    // join_logo_scp向けの環境変数を設定
    const tstring clioutpath = setting_.getOutFileBaseWithoutPrefix() + _T(".") + setting_.getOutputExtention(setting_.getFormat());
    SetTemporaryEnvironmentVariable tmpvar;
    tmpvar.set(_T("CLI_IN_PATH"), setting_.getSrcFilePath().c_str());
    tmpvar.set(_T("TS_IN_PATH"), setting_.getSrcFileOriginalPath().c_str());
    tmpvar.set(_T("SERVICE_ID"), StringFormat(_T("%d"), serviceId).c_str());
    tmpvar.set(_T("CLI_OUT_PATH"), clioutpath.c_str());
    ctx.infoF(_T("CLI_IN_PATH  : %s"), setting_.getSrcFilePath());
    ctx.infoF(_T("TS_IN_PATH   : %s"), setting_.getSrcFileOriginalPath());
    ctx.infoF(_T("SERVICE_ID   : %d"), serviceId);
    ctx.infoF(_T("CLI_OUT_PATH : %s"), clioutpath);
    MySubProcess process(args);
    process.start();
    int exitCode = process.join();
    if (exitCode != 0) {
        THROWF(FormatException, "join_logo_scp.exeがエラーコード(%d)を返しました", exitCode);
    }
}

void CMAnalyze::readDiv(int videoFileIndex, int numFrames) {
    File file(setting_.getTmpDivPath(videoFileIndex), _T("r"));
    std::string str;
    divs.clear();
    while (file.getline(str)) {
        if (str.size()) {
            divs.push_back(std::atoi(str.c_str()));
        }
    }
    // 正規化
    if (divs.size() == 0) {
        divs.push_back(0);
    }
    if (divs.front() != 0) {
        divs.insert(divs.begin(), 0);
    }
    divs.push_back(numFrames);
}

bool CMAnalyze::readSceneChangesFromFile(const tstring& path) {
    File file(path, _T("r"));
    std::string str;

    // ヘッダ部分をスキップ
    while (file.getline(str)) {
        if (starts_with(str, "----")) {
            break;
        }
    }
    if (!starts_with(str, "----")) {
        return false;
    }

    std::regex re0("mute\\s*(\\d+):\\s*(\\d+)\\s*-\\s*(\\d+).*");
    std::regex re1("\\s*SCPos:\\s*(\\d+).*");

    while (file.getline(str)) {
        std::smatch m;
        if (std::regex_search(str, m, re0)) {
            //std::stoi(m[1].str());
            //std::stoi(m[2].str());
        } else if (std::regex_search(str, m, re1)) {
            sceneChanges.push_back(std::stoi(m[1].str()));
        }
    }
    return true;
}

void CMAnalyze::readSceneChanges(int videoFileIndex) {
    sceneChanges.clear();
    if (readSceneChangesFromFile(setting_.getTmpChapterExeOutPath(videoFileIndex))) {
        return;
    }
    if (readSceneChangesFromFile(setting_.getTmpChapterExeErrPath(videoFileIndex))) {
        return;
    }
    THROW(FormatException, "ChapterExe.exeの標準出力・標準エラー出力から解析結果が読めません");
}

bool CMAnalyze::hasLogoOffInJL(const ConfigWrapper& setting) {
    File file(setting.getJoinLogoScpCmdPath(), _T("r"));
    std::string str;
    while (file.getline(str)) {
        // str の # 以降は削除する (コメント)
        auto pos = str.find('#');
        if (pos != std::string::npos) {
            str.erase(pos);
        }
        // LogoOff があるかどうか
        if (str.find("LogoOff") != std::string::npos) {
            return true;
        }
    }
    return false;
}

void CMAnalyze::makeCMZones(int numFrames) {
    std::deque<int> split(trims.begin(), trims.end());
    split.push_front(0);
    split.push_back(numFrames);

    for (int i = 1; i < (int)split.size(); i++) {
        if (split[i] < split[i - 1]) {
            THROW(FormatException, "join_logo_scp.exeの出力AVSファイルが不正です");
        }
    }

    cmzones.clear();
    for (int i = 0; i < (int)split.size(); i += 2) {
        EncoderZone zone = { split[i], split[i + 1] };
        if (zone.endFrame - zone.startFrame > 0) {
            cmzones.push_back(zone);
        }
    }
}
MakeChapter::MakeChapter(AMTContext& ctx,
    const ConfigWrapper& setting,
    const StreamReformInfo& reformInfo,
    int videoFileIndex,
    const std::vector<int>& trims)
    : AMTObject(ctx)
    , setting(setting)
    , reformInfo(reformInfo) {
    const auto path = setting.getTmpJlsPath(videoFileIndex);
    auto elements = readJls(path);
    if (elements.empty()) {
        THROWF(FormatException, "join_logo_scp.exeの詳細ファイルに有効なチャプター区間がありません: %s", path.c_str());
    }
    makeBase(trims, std::move(elements));
}

extern "C" AMATSUKAZE_API int CheckGeneratedCmOutputForTest(
    const tchar* workDir, int numFrames) {
    try {
        AMTContext ctx;
        Config config{};
        config.resumeDir = workDir;
        config.encoderFilter = ENCODER_INVALID;
        config.noRemoveTmp = true;
        ConfigWrapper setting(ctx, config);
        setting.CreateTempDir();

        const auto trims = ReadGeneratedTrimAVS(setting.getTmpTrimAVSPath(0), numFrames);
        std::vector<FileVideoFrameInfo> video;
        std::vector<FileAudioFrameInfo> audio;
        std::vector<CaptionItem> caption;
        std::vector<StreamEvent> events;
        std::vector<TimeInfo> times;
        StreamReformInfo reformInfo(ctx, 1, video, audio, caption, events, times);
        MakeChapter chapter(ctx, setting, reformInfo, 0, trims);
        return 0;
    } catch (const FormatException&) {
        return 1;
    } catch (...) {
        return -1;
    }
}

void MakeChapter::exec(EncodeFileKey key) {
    auto filechapters = makeFileChapter(key);
    if (filechapters.size() > 0) {
        writeChapter(filechapters, key);
    }
}

std::vector<MakeChapter::JlsElement> MakeChapter::readJls(const tstring& jlspath) {
    File file(jlspath, _T("r"));
    // 旧形式と注記に従来どおり対応し、チャプターと認識された行だけ検証する。
    static const std::regex row(R"(^\s*(\d+)\s+(-?\d+)\s+(\d+)\s+[-\d]+\s+\d+.*:(\S+))");
    static const std::regex oldRow(R"(^\s*(\d+)\s+(-?\d+)\s+(\d+)\s+[-\d]+\s+\d+)");
    std::vector<JlsElement> elements;
    std::string line;
    while (file.getline(line)) {
        std::smatch match;
        const bool hasComment = std::regex_search(line, match, row);
        if (!hasComment && !std::regex_search(line, match, oldRow)) continue;
        int start = 0, last = 0, seconds = 0;
        try {
            start = std::stoi(match[1].str());
            last = std::stoi(match[2].str());
            seconds = std::stoi(match[3].str());
        } catch (const std::out_of_range&) {
            THROWF(FormatException, "join_logo_scp.exeの詳細ファイルの数値が範囲外です: %s", jlspath.c_str());
        }
        if (last == std::numeric_limits<int>::max() || start > last) {
            THROWF(FormatException, "join_logo_scp.exeの詳細ファイルのチャプター区間が不正です: %s", jlspath.c_str());
        }
        elements.push_back({ start, last + 1, seconds, hasComment ? match[4].str() : "" });
    }
    return elements;
}

/* static */ bool MakeChapter::startsWith(const std::string& s, const std::string& prefix) {
    auto size = prefix.size();
    if (s.size() < size) return false;
    return std::equal(std::begin(prefix), std::end(prefix), std::begin(s));
}

void MakeChapter::makeBase(std::vector<int> trims, std::vector<JlsElement> elements) {
    // isCut, isCMフラグを生成
    for (int i = 0; i < (int)elements.size(); i++) {
        auto& e = elements[i];
        const int midpoint = e.frameStart + (e.frameEnd - e.frameStart) / 2;
        int trimIdx = (int)(std::lower_bound(trims.begin(), trims.end(), midpoint) - trims.begin());
        e.isCut = !(trimIdx % 2);
        e.isCM = (e.comment == "CM");
        e.isOld = (e.comment.size() == 0);
    }

    // 余分なものはマージ
    JlsElement cur = elements[0];
    for (int i = 1; i < (int)elements.size(); i++) {
        auto& e = elements[i];
        bool isMerge = false;
        if (cur.isCut && e.isCut) {
            if (cur.isCM == e.isCM) {
                isMerge = true;
            }
        }
        if (isMerge) {
            cur.frameEnd = e.frameEnd;
            cur.seconds += e.seconds;
        } else {
            chapters.push_back(cur);
            cur = e;
        }
    }
    chapters.push_back(cur);

    // コメントをチャプター名に変更
    int nChapter = -1;
    bool prevCM = true;
    for (int i = 0; i < (int)chapters.size(); i++) {
        auto& c = chapters[i];
        if (c.isCut) {
            if (c.isCM || c.isOld) c.comment = "CM";
            else c.comment = "CM?";
            prevCM = true;
        } else {
            bool showSec = false;
            if (startsWith(c.comment, "Trailer") ||
                startsWith(c.comment, "Sponsor") ||
                startsWith(c.comment, "Endcard") ||
                startsWith(c.comment, "Edge") ||
                startsWith(c.comment, "Border") ||
                c.seconds == 60 ||
                c.seconds == 90) {
                showSec = true;
            }
            if (prevCM) {
                nChapter++;
                prevCM = false;
            }
            c.comment = 'A' + (nChapter % 26);
            if (showSec) {
                c.comment += std::to_string(c.seconds) + "Sec";
            }
        }
    }
}

std::vector<MakeChapter::JlsElement> MakeChapter::makeFileChapter(EncodeFileKey key) {
    const auto& outFrames = reformInfo.getEncodeFile(key).videoFrames;

    // チャプターを分割後のフレーム番号に変換
    std::vector<JlsElement> cvtChapters;
    for (int i = 0; i < (int)chapters.size(); i++) {
        const auto& c = chapters[i];
        JlsElement fc = c;
        fc.frameStart = (int)(std::lower_bound(outFrames.begin(), outFrames.end(), c.frameStart) - outFrames.begin());
        fc.frameEnd = (int)(std::lower_bound(outFrames.begin(), outFrames.end(), c.frameEnd) - outFrames.begin());
        cvtChapters.push_back(fc);
    }

    // 短すぎるチャプターは消す
    auto& vfmt = reformInfo.getFormat(key).videoFormat;
    int fps = (int)std::round((float)vfmt.frameRateNum / vfmt.frameRateDenom);
    std::vector<JlsElement> fileChapters;
    JlsElement cur = { 0 };
    for (int i = 0; i < (int)cvtChapters.size(); i++) {
        auto& c = cvtChapters[i];
        if (c.frameEnd - c.frameStart < fps * 2) { // 2秒以下のチャプターは消す
            cur.frameEnd = c.frameEnd;
        } else if (cur.comment.size() == 0) {
            // まだ中身を入れていない場合は今のチャプターを入れる
            int start = cur.frameStart;
            cur = c;
            cur.frameStart = start;
        } else {
            // もう中身が入っているので、出力
            fileChapters.push_back(cur);
            cur = c;
        }
    }
    if (cur.comment.size() > 0) {
        fileChapters.push_back(cur);
    }

    return fileChapters;
}

void MakeChapter::writeChapter(const std::vector<JlsElement>& chapters, EncodeFileKey key) {
    ctx.infoF(_T("ファイル: %d-%d-%d %s"), key.video, key.format, key.div, CMTypeToString(key.cm));

    StringBuilder sb;
    for (int i = 0; i < (int)chapters.size(); i++) {
        auto& c = chapters[i];

        ctx.infoF(_T("%5d: %s"), c.frameStart, char_to_tstring(c.comment));

        int ms = 0;
        if (setting.getFormat() == FORMAT_TSREPLACE) {
            // tsreplace時のみ:
            // 出力フレーム列(Trim/CM適用後)に対する経過時間(ms)を、フレームごとのframeDuration(90kHz)から算出する。
            // drop(PTSギャップ)がある場合も、StreamReform側でframeDurationに反映されるので同期が維持できる。
            const auto& outFrames = reformInfo.getEncodeFile(key).videoFrames;
            const auto& srcFrames = reformInfo.getFilterSourceFrames(key.video);
            std::vector<double> prefixMs(outFrames.size() + 1, 0.0);
            for (size_t k = 0; k < outFrames.size(); k++) {
                const int idx = outFrames[k];
                double dur90k = 0.0;
                if (idx >= 0 && idx < (int)srcFrames.size()) {
                    dur90k = srcFrames[idx].frameDuration;
                }
                if (!(dur90k > 0.0) || !std::isfinite(dur90k)) {
                    dur90k = 0.0;
                }
                prefixMs[k + 1] = prefixMs[k] + dur90k * 1000.0 / MPEG_CLOCK_HZ;
            }
            const int start = std::max(0, std::min((int)outFrames.size(), c.frameStart));
            ms = (int)std::llround(prefixMs[start]);
        } else {
            // 従来動作: 固定fpsで積算
            auto& vfmt = reformInfo.getFormat(key).videoFormat;
            float frameMs = (float)vfmt.frameRateDenom / vfmt.frameRateNum * 1000.0f;
            ms = (int)std::round(c.frameStart * frameMs);
        }
        int s = ms / 1000;
        int m = s / 60;
        int h = m / 60;
        int ss = ms % 1000;
        s %= 60;
        m %= 60;
        h %= 60;

        sb.append("CHAPTER%02d=%02d:%02d:%02d.%03d\n", (i + 1), h, m, s, ss);
        sb.append("CHAPTER%02dNAME=%s\n", (i + 1), c.comment);
    }

    File file(setting.getTmpChapterPath(key), _T("w"));
    file.write(sb.getMC());
}
