#pragma once

/**
* Amtasukaze CM Analyze
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/
#pragma once

#include <fstream>
#include <string>
#include <iostream>
#include <memory>
#include <regex>
#include <array>

#include "StreamUtils.h"
#include "TranscodeSetting.h"
#include "LogoScan.h"
#include "ProcessThread.h"
#include "PerformanceUtil.h"
#include "StreamReform.h"

class SetTemporaryEnvironmentVariable {
private:
    std::vector<tstring> varnames;
public:
    SetTemporaryEnvironmentVariable() : varnames() {
    }
#if defined(_WIN32) || defined(_WIN64)
    ~SetTemporaryEnvironmentVariable() {
        for (const auto& name : varnames) {
            SetEnvironmentVariable(name.c_str(), nullptr);
        }
    }
    bool set(const tstring& name, const tstring& value) {
        varnames.push_back(name);
        return SetEnvironmentVariable(name.c_str(), value.c_str());
    }
#else
    ~SetTemporaryEnvironmentVariable() {
        for (const auto& name : varnames) {
            unsetenv(name.c_str());
        }
    }
    bool set(const std::string& name, const std::string& value) {
        varnames.push_back(name);
        // setenvの第3引数は上書きを許可するかどうか（1で許可）
        return (setenv(name.c_str(), value.c_str(), 1) == 0);
    }
#endif
};

// ロゴが採用されなかった理由。最終エラーで「検出失敗のあと何が失敗したか」を出すために使う。
enum class LogoMatchFailKind {
    None = 0,
    Registered,
    AutoRect,
    AutoGenerate,
    AutoRematch,
    AutoOther,
};

// 解析キャッシュから渡す、映像ごとのロゴ解析再利用候補。
struct AnalysisCacheLogoReuseData {
    bool hasCachedCandidateData = false;
    bool hasSelectedLogo = false;
    tstring selectedLogoPath;
    logo::LogoContentHash selectedLogoHash = {};
    std::vector<logo::LogoContentHash> detectionLogoHashes;
    std::vector<logo::LogoContentHash> eraseLogoHashes;
    std::vector<uint8_t> logoFrameBytes;
    std::vector<std::pair<int32_t, int32_t>> scanRanges;
};

class CMAnalyze : public AMTObject {
public:
    CMAnalyze(AMTContext& ctx,
        const ConfigWrapper& setting);

    void analyze(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const bool analyzeChapterAndCM);
    void setAnalysisCacheLogoReuse(AnalysisCacheLogoReuseData data) { analysisCacheLogoReuse = std::move(data); }
    bool didAnalysisCacheLogoCacheMiss() const { return analysisCacheLogoCacheAttempted && !analysisCacheLogoCacheHit; }
    bool didAttemptAnalysisCacheLogoAnalysis() const { return analysisCacheLogoAnalysisAttempted; }
    static bool hasLogoOffInJL(const ConfigWrapper& setting);

    const tstring& getLogoPath() const { return logopath; }
    const tstring& getLogoMatchFailMessage() const { return logoMatchFailMessage; }
    const std::vector<int>& getTrims() const { return trims; }
    const std::vector<EncoderZone>& getZones() const { return cmzones; }
    const std::vector<int>& getDivs() const { return divs; }
    const std::vector<logo::LogoLoadHash>& getLogoLoadHashes() const { return logoLoadHashes; }
    const logo::LogoLoadHash& getSelectedLogoLoadHash() const { return selectedLogoLoadHash; }
    const std::vector<std::pair<int32_t, int32_t>>& getLogoScanRanges() const { return logoScanRanges; }

    // PMT変更情報からCM追加認識
    void applyPmtCut(
        int numFrames, const double* rates,
        const std::vector<int>& pidChanges);

    void inputTrimAVS(int numFrames, const tstring& trimavsPath);
    void inputDivFile(int numFrames, const tstring& divFilePath);

    void restore(const tstring& logoPath, const std::vector<int>& trims, const std::vector<int>& divs, const int numFrames);

private:
    class MySubProcess : public EventBaseSubProcess {
    public:
        MySubProcess(const tstring& args, File* out = nullptr, File* err = nullptr);
    protected:
        File* out;
        File* err;
        virtual void onOut(bool isErr, MemoryChunk mc);
    };

    const ConfigWrapper& setting_;

    bool logoAnalysisDone;
    tstring logopath;
    AnalysisCacheLogoReuseData analysisCacheLogoReuse;
    bool analysisCacheLogoCacheAttempted;
    bool analysisCacheLogoCacheHit;
    bool analysisCacheLogoAnalysisAttempted;
    std::vector<logo::LogoLoadHash> logoLoadHashes;
    logo::LogoLoadHash selectedLogoLoadHash;
    std::vector<std::pair<int32_t, int32_t>> logoScanRanges;
    LogoMatchFailKind logoMatchFailKind;
    tstring logoMatchFailMessage;

    void setLogoMatchFail(LogoMatchFailKind kind);
    std::vector<int> trims;
    std::vector<EncoderZone> cmzones;
    std::vector<int> sceneChanges;
    std::vector<int> divs;

    void analyzeLogo(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, Stopwatch& sw, const tstring& avspath);

    void analyzeChapterCM(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, Stopwatch& sw, const tstring& avspath);

    tstring makeAVSFile(int videoFileIndex, const VideoFormat& inputFormat, const bool forChapterExe);

    std::string makePreamble();

    int getPreferredThreads(const int processorCount) const;

    void logoFrame(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const tstring& avspath);

    // ロゴ不一致時に自動ロゴ枠検出→ロゴ生成→仮ロゴで再解析を試行する
    bool tryAutoDetectAndRetryLogo(const int serviceId, const int videoFileIndex, const VideoFormat& inputFormat, const int numFrames, const tstring& avspath);

    tstring MakeChapterExeArgs(int videoFileIndex, const VideoFormat& inputFormat, const tstring& avspath);

    void chapterExe(int videoFileIndex, const VideoFormat& inputFormat, const tstring& avspath);

    tstring MakeJoinLogoScpArgs(int videoFileIndex);

    void joinLogoScp(int videoFileIndex, int serviceId);

    void readTrimAVS(int videoFileIndex, int numFrames);

    void readTrimAVS(std::string str, int numFrames);

    void readDiv(int videoFileIndex, int numFrames);

    bool readSceneChangesFromFile(const tstring& path);

    void readSceneChanges(int videoFileIndex);

    void makeCMZones(int numFrames);
};

class MakeChapter : public AMTObject {
public:
    MakeChapter(AMTContext& ctx,
        const ConfigWrapper& setting,
        const StreamReformInfo& reformInfo,
        int videoFileIndex,
        const std::vector<int>& trims);

    void exec(EncodeFileKey key);

private:
    struct JlsElement {
        int frameStart;
        int frameEnd;
        int seconds;
        std::string comment;
        bool isCut;
        bool isCM;
        bool isOld;
    };

    const ConfigWrapper& setting;
    const StreamReformInfo& reformInfo;

    std::vector<JlsElement> chapters;

    std::vector<JlsElement> readJls(const tstring& jlspath);

    static bool startsWith(const std::string& s, const std::string& prefix);

    void makeBase(std::vector<int> trims, std::vector<JlsElement> elements);

    std::vector<JlsElement> makeFileChapter(EncodeFileKey key);

    void writeChapter(const std::vector<JlsElement>& chapters, EncodeFileKey key);
};

