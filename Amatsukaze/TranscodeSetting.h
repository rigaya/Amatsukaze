#pragma once

/**
* Amtasukaze Transcode Setting
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/
#pragma once

#include <string>

#include "AudioFormatChange.h"
#include "StreamUtils.h"
#include "CoreUtils.hpp"
#include "InterProcessComm.h"
#include "NicoJKSource.h"

struct EncoderOptionInfo;

enum ENUM_ENCODER {
    ENCODER_INVALID = -1, // 無効値 (未指定・不明な指定)
    ENCODER_X264 = 0,
    ENCODER_X265,
    ENCODER_QSVENC,
    ENCODER_NVENC,
    ENCODER_VCEENC,
    ENCODER_SVTAV1,
    ENCODER_X262,
};

struct EncoderZone {
    int startFrame;
    int endFrame;
};

// BitrateZoneの表示時刻が未算出であることを示す値
constexpr double BITRATE_ZONE_SEC_UNSET = -1.0;

struct BitrateZone : EncoderZone {
    double bitrate;
    double qualityOffset;
    // ゾーンの表示時刻(秒)
    // 負値(BITRATE_ZONE_SEC_UNSET)は未算出を表し、その場合はフレーム番号指定にフォールバックする
    double startSec;
    double endSec;

    BitrateZone();
    BitrateZone(EncoderZone zone);
    BitrateZone(EncoderZone zone, double bitrate, double qualityOffset);

    // 表示時刻が算出済みかどうか
    bool hasTimeRange() const;
};

namespace av {

// カラースペース3セット
// エンコーダごとに受理する文字列表現が異なるため、FFmpegの列挙値から変換する

// 3原色
const char* getColorPrimStr(int color_prim, ENUM_ENCODER encoder);

// ガンマ
const char* getTransferCharacteristicsStr(int transfer_characteritics, ENUM_ENCODER encoder);

// 変換係数
const char* getColorSpaceStr(int color_space, ENUM_ENCODER encoder);

} // namespace av {

enum ENUM_FORMAT {
    FORMAT_MP4,
    FORMAT_MKV,
    FORMAT_M2TS,
    FORMAT_TS,
    FORMAT_TSREPLACE,
};

// 字幕生成モード
enum SUBTITLE_MODE {
    SUBMODE_ARIB = 0,            // ARIB字幕を使用
    SUBMODE_WHISPER_FALLBACK,    // ARIBが無い場合のみwhisperで生成
    SUBMODE_WHISPER_ALWAYS       // 常にwhisperで生成
};

struct BitrateSetting {
    double a, b;
    double h264;
    double h265;

    double getTargetBitrate(VIDEO_STREAM_FORMAT format, double srcBitrate) const;
};

const tchar* encoderToString(ENUM_ENCODER encoder);

bool encoderOutputInContainer(const ENUM_ENCODER encoder, const ENUM_FORMAT format);

tstring makeEncoderArgs(
    ENUM_ENCODER encoder,
    const tstring& binpath,
    const tstring& options,
    const VideoFormat& fmt,
    const tstring& timecodepath,
    int vfrTimingFps,
    const ENUM_FORMAT format,
    const tstring& outpath,
    bool sarInContainerOnly);

tstring makeEncoderFilterArgs(
    const tstring& binpath,
    const tstring& options,
    const VideoFormat& fmt,
    const tstring& inputTimecodePath,
    const tstring& outputTimecodePath,
    ENUM_ENCODER outputEncoder);

enum ENUM_AUDIO_ENCODER {
    AUDIO_ENCODER_INVALID = -1, // 無効値 (不明な指定)
    AUDIO_ENCODER_NONE = 0,
    AUDIO_ENCODER_NEROAAC,
    AUDIO_ENCODER_QAAC,
    AUDIO_ENCODER_FDKAAC,
    AUDIO_ENCODER_OPUSENC,
};

const tchar* audioEncoderToString(ENUM_AUDIO_ENCODER fmt);

tstring makeAudioEncoderArgs(
    ENUM_AUDIO_ENCODER encoder,
    const tstring& binpath,
    const tstring& options,
    int kbps,
    const tstring& outpath);

std::vector<std::pair<tstring, bool>> makeMuxerArgs(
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
    const std::vector<tstring>& audioTrackNames = std::vector<tstring>(),
    const std::vector<tstring>& audioTrackLanguages = std::vector<tstring>());

tstring makeTimelineEditorArgs(
    const tstring& binpath,
    const tstring& inpath,
    const tstring& outpath,
    const tstring& timecodepath);

tstring cmOutMaskToString(int outmask);

enum AMT_CLI_MODE {
    AMT_CLI_TS,
    AMT_CLI_GENERIC,
};

enum AMT_PRINT_PREFIX {
    AMT_PREFIX_DEFAULT,
    AMT_PREFIX_TIME,
};

class TempDirectory : AMTObject, NonCopyable {
public:
    TempDirectory(AMTContext& ctx, const tstring& tmpdir, bool noRemoveTmp, const tstring& resumeDir);
    ~TempDirectory();

    void Initialize();

    tstring path() const;

private:
    tstring path_;
    bool initialized_;
    bool noRemoveTmp_;
    tstring resumeDir_;

    tstring genPath(const tstring& base, int code);
};

const char* GetCMSuffix(CMType cmtype);

const char* GetNicoJKSuffix(NicoJKType type);

inline constexpr auto TS_ANALYZE_MODE = _T("ts_analyze");

struct Config {
    // 一時フォルダ
    tstring workDir;
    tstring resumeDir;
    tstring analysisCachePath;
    tstring mode;
    tstring modeArgs; // テスト用
    // 入力ファイルパス（拡張子を含む）
    tstring srcFilePath;
    // 入力ファイルパス(オリジナル)（拡張子を含む）
    tstring srcFilePathOrg;
    // 出力ファイルパス（拡張子を除く）
    tstring outVideoPath;
    // 結果情報JSON出力パス
    tstring outInfoJsonPath;
    // DRCSマッピングファイルパス
    tstring drcsMapPath;
    tstring drcsOutPath;
    // フィルタパス
    tstring filterScriptPath;
    tstring postFilterScriptPath;
    // エンコーダ設定
    ENUM_ENCODER encoder;
    tstring encoderPath;
    tstring encoderOptions;
    ENUM_ENCODER encoderFilter; // エンコーダフィルタ。無効時は ENCODER_INVALID
    tstring encoderFilterPath;
    tstring encoderFilterOptions;
    // エンコーダフィルタでインタレース解除を行うか
    // (フィルタのオプション文字列を解析して推測すると取りこぼすため、GUI側の設定を明示的に受け取る)
    bool encoderFilterDeinterlace;
    // 追加オプションをコンテナに記録する（mp4/mkv出力時のみ有効）
    bool muxerAddEncoderCmd;
    // SAR比をエンコーダに渡さず、mp4/mkvコンテナのみに記録する
    bool sarInContainerOnly;
    std::pair<int, int> userSAR;
    ENUM_AUDIO_ENCODER audioEncoder;
    AUDIO_FORMAT_CHANGE_MODE audioFormatChangeMode = AFC_SPLIT;
    bool ignoreVideoDisplayChanges = false;
    tstring audioEncoderPath;
    tstring audioEncoderOptions;
    tstring muxerPath;
    tstring timelineditorPath;
    tstring mp4boxPath;
    tstring mkvmergePath;
    // Whisper 実行ファイルのパス
    tstring whisperPath;
    // Whisper モデル名
    tstring whisperModel;
    // Whisper 追加オプション
    tstring whisperOption;
    // Whisper を映像エンコードと並列実行するかどうか
    bool whisperParallel;
    // 字幕生成モード
    SUBTITLE_MODE subtitleMode;
    tstring nicoConvAssPath;
    // --nicoassでNicoConvASSを明示した(Windows)。--nicojkassもあれば、nicojk_assは先行放送のコメントと手動の取得元にだけ使う
    bool nicoConvAssSpecified = false;
    tstring nicoJKAssPath;
    NicoJKSourceSpec nicoJKSource;
    tstring nicoConvChSidPath;
    bool exclusiveBatExec;
    tstring preEncBatchFile;
    ENUM_FORMAT format;
    bool tsreplaceRemoveTypeD;
    // tsreplaceの--startup-preroll値(ms) 0以下なら指定しない
    int tsreplaceStartupPreroll;
    bool muxTsTemp;
    bool useMKVWhenSubExist;
    bool mpeg2Partial;
    bool splitSub;
    bool twoPass;
    bool autoBitrate;
    bool chapter;
    bool outputChapter;
    bool subtitles;
    bool pgsSub = true;
    tstring pgsFontFamily;
    int nicojkmask;
    bool useNicoJKLog;
    BitrateSetting bitrate;
    double bitrateCM;
    double cmQualityOffset;
    int cmCutOffsetFrames;
    double x265TimeFactor;
    int serviceId;
    DecoderSetting decoderSetting;
    int audioBitrateInKbps;
    int numEncodeBufferFrames;
    int encoderParallel;
    int minOutputDuration;
    // CM解析用設定
    std::vector<tstring> logoPath;
    std::vector<tstring> eraseLogoPath;
    bool ignoreNoLogo;
    bool ignoreNoDrcsMap;
    bool ignoreNicoJKError;
    double pmtCutSideRate[2];
    bool looseLogoDetection;
    bool noLogoInCM;
    bool noDelogo;
    bool parallelLogoAnalysis;
    int numParallelLogoAnalysis;
    bool directLogoAnalysis;
    int maxFadeLength;
    // 自動ロゴ検出設定
    int autoLogoDetect;              // 0:無効, 1:有効
    int autoLogoDetectSearchFrames;
    int autoLogoDetectDivX;
    int autoLogoDetectDivY;
    int autoLogoDetectBlockSize;
    int autoLogoDetectThreshold;
    int autoLogoDetectMarginX;
    int autoLogoDetectMarginY;
    tstring chapterExePath;
    tstring chapterExeOptions;
    tstring joinLogoScpPath;
    tstring joinLogoScpCmdPath;
    tstring joinLogoScpOptions;
    // WebVTT生成用ツール
    tstring tsreadexPath;
    tstring b24tovttPath;
    tstring psisiarcPath;
    bool webvtt;
    int cmoutmask;
    tstring trimavsPath;
    tstring divFilePath;
    // CM解析のみ実行時にTrim・分割点情報を入力ディレクトリへコピーする
    bool copyTrimAVS;
    // chapter_exeの解析結果を入力ディレクトリへ出力する
    bool outputChapterExe;
    // 検出モード用
    int maxframes;
    // ホストプロセスとの通信用
    pipe_handle_t inPipe;
    pipe_handle_t outPipe;
    int affinityGroup;
    uint64_t affinityMask;
    // デバッグ用設定
    bool dumpStreamInfo;
    bool systemAvsPlugin;
    bool noRemoveTmp;
    bool dumpFilter;
    AMT_PRINT_PREFIX printPrefix;
};

class ConfigWrapper : public AMTObject {
public:
    ConfigWrapper(
        AMTContext& ctx,
        const Config& conf);

    tstring getMode() const;
    bool isTsAnalyzeOnly() const;
    bool isAnalysisOnly() const;

    tstring getModeArgs() const;

    tstring getResumeDir() const;

    tstring getAnalysisCachePath() const;

    tstring getSrcFilePath() const;

    tstring getSrcFileOriginalPath() const;

    tstring getOutInfoJsonPath() const;

    tstring getFilterScriptPath() const;

    tstring getPostFilterScriptPath() const;

    ENUM_ENCODER getEncoder() const;

    tstring getEncoderPath() const;

    tstring getEncoderOptions() const;

    bool isEncoderFilterEnabled() const;

    bool isEncoderFilterSeparate() const;

    ENUM_ENCODER getEncoderFilter() const;

    tstring getEncoderFilterPath() const;

    tstring getEncoderFilterOptions() const;

    bool isEncoderFilterDeinterlace() const;

    bool getMuxerAddEncoderCmd() const;

    bool getSARInContainerOnly() const;

    std::pair<int, int> getUserSAR() const;

    ENUM_AUDIO_ENCODER getAudioEncoder() const;

    bool isEncodeAudio() const;

    AUDIO_FORMAT_CHANGE_MODE getAudioFormatChangeMode() const;

    bool isIgnoreVideoDisplayChanges() const;

    tstring getAudioEncoderPath() const;

    tstring getAudioEncoderOptions() const;

    bool isExclusiveBatExec() const;

    tstring getPreEncBatchFile() const;

    ENUM_FORMAT getFormat() const;

    bool getTsreplaceRemoveTypeD() const;

    int getTsreplaceStartupPreroll() const;

    bool isMuxTsTempEnabled() const;

    bool getUseMKVWhenSubExist() const;

    bool isMpeg2PartialEnabled() const;

    bool isFormatVFRSupported() const;

    tstring getMuxerPath() const;

    tstring getTimelineEditorPath() const;

    tstring getMp4BoxPath() const;

    tstring getMkvMergePath() const;
    tstring getWhisperPath() const;
    tstring getWhisperModel() const;
    tstring getWhisperOption() const;
    SUBTITLE_MODE getSubtitleMode() const;
    bool isWhisperParallelEnabled() const;

    tstring getNicoConvAssPath() const;

    tstring getNicoJKAssPath() const;
    const NicoJKSourceSpec& getNicoJKSource() const { return conf.nicoJKSource; }

    bool isNicoJKAssEnabled() const;
    bool isNicoConvAssPreferred() const;

    tstring getNicoConvChSidPath() const;

    bool isSplitSub() const;

    bool isTwoPass() const;

    bool isAutoBitrate() const;

    bool isChapterEnabled() const;

    bool isOutputChapterEnabled() const;

    bool isSubtitlesEnabled() const;

    bool isPgsSubEnabled() const;

    tstring getPgsFontFamily() const;

    bool isNicoJKEnabled() const;


    bool isUseNicoJKLog() const;

    int getNicoJKMask() const;

    BitrateSetting getBitrate() const;

    double getBitrateCM() const;

    double getCMQualityOffset() const;
    int getCmCutOffsetFrames() const;

    double getX265TimeFactor() const;

    int getServiceId() const;

    DecoderSetting getDecoderSetting() const;

    int getAudioBitrateInKbps() const;

    int getNumEncodeBufferFrames() const;

    int getEncoderParallel() const;

    int getMinOutputDuration() const;

    const std::vector<tstring>& getLogoPath() const;

    const std::vector<tstring>& getEraseLogoPath() const;

    bool isIgnoreNoLogo() const;

    bool isIgnoreNoDrcsMap() const;

    bool isIgnoreNicoJKError() const;

    bool isPmtCutEnabled() const;

    const double* getPmtCutSideRate() const;

    bool isLooseLogoDetection() const;

    bool isNoLogoInCM() const;

    bool isNoDelogo() const;

    bool isParallelLogoAnalysis() const;

    int getNumParallelLogoAnalysis() const;

    bool isDirectLogoAnalysis() const;

    int getMaxFadeLength() const;

    bool isAutoLogoDetectEnabled() const;
    int getAutoLogoDetect() const;
    int getAutoLogoDetectSearchFrames() const;
    int getAutoLogoDetectDivX() const;
    int getAutoLogoDetectDivY() const;
    int getAutoLogoDetectBlockSize() const;
    int getAutoLogoDetectThreshold() const;
    int getAutoLogoDetectMarginX() const;
    int getAutoLogoDetectMarginY() const;

    tstring getChapterExePath() const;

    tstring getChapterExeOptions() const;

    tstring getJoinLogoScpPath() const;

    tstring getJoinLogoScpCmdPath() const;

    tstring getJoinLogoScpOptions() const;

    tstring getTrimAVSPath() const;
    tstring getDivFilePath() const;
    bool isCopyTrimAVSEnabled() const;
    bool isOutputChapterExeEnabled() const;
    tstring getChapterExeOutputPath(int vindex) const;

    bool isWebVTTEnabled() const;

    tstring getTsReadExPath() const;
    tstring getB24ToVttPath() const;
    tstring getPsisiarcPath() const;
    tstring getTmpRawTSPath() const;
    tstring getTmpTsReadExDumpPath() const;
    tstring getTmpB24CutChapterPath(EncodeFileKey key) const;
    tstring getTmpTSReplaceCutListPath(EncodeFileKey key) const;
    tstring getTmpVTTFilePath(EncodeFileKey key, int langindex) const;
    tstring getTmpPSCFilePath(EncodeFileKey key) const;

    tstring getTmpWhisperDir() const;
    tstring getTmpWhisperJsonPath(EncodeFileKey key, int aindex) const;
    tstring getTmpWhisperFilenameWithoutExt(EncodeFileKey key, int aindex) const;
    tstring getTmpWhisperSrtPath(EncodeFileKey key, int aindex) const;
    tstring getTmpWhisperWavPath(EncodeFileKey key, int aindex) const;
    tstring getTmpWhisperVttPath(EncodeFileKey key, int aindex) const;

    const std::vector<CMType>& getCMTypes() const;

    const std::vector<NicoJKType>& getNicoJKTypes() const;

    int getMaxFrames() const;

    pipe_handle_t getInPipe() const;

    pipe_handle_t getOutPipe() const;

    int getAffinityGroup() const;

    uint64_t getAffinityMask() const;

    bool isDumpStreamInfo() const;

    bool isNoRemoveTmp() const;

    bool isSystemAvsPlugin() const;

    AMT_PRINT_PREFIX getPrintPrefix() const;

    tstring getTmpDir() const;

    tstring getAudioFilePath() const;

    tstring getWaveFilePath() const;

    tstring getIntVideoFilePath(int index) const;

    tstring getStreamInfoPath() const;

    tstring getTmpStreamInfoPath() const;

    tstring getTmpResumePath() const;

    tstring getEncVideoFilePath(EncodeFileKey key) const;

    tstring getEncVideoOptionFilePath(EncodeFileKey key) const;

    tstring getAfsTimecodePath(EncodeFileKey key) const;

    tstring getAvsTmpPath(EncodeFileKey key) const;

    tstring getAvsDurationPath(EncodeFileKey key) const;

    tstring getAvsTimecodePath(EncodeFileKey key) const;

    tstring getEncoderFilterTimecodePath(EncodeFileKey key) const;

    tstring getFilterAvsPath(EncodeFileKey key) const;

    tstring getEncStatsFilePath(EncodeFileKey key) const;

    tstring getIntAudioFilePath(EncodeFileKey key, int aindex, ENUM_AUDIO_ENCODER encoder) const;

    tstring getTmpASSFilePath(EncodeFileKey key, int langindex) const;

    tstring getTmpSRTFilePath(EncodeFileKey key, int langindex) const;

    tstring getTmpPGSFilePath(EncodeFileKey key, int langindex) const;

    tstring getTmpAMTSourcePath(int vindex) const;

    tstring getTmpSourceAVSPath(int vindex) const;

    tstring getTmpSourceAVS8bitPath(int vindex) const;

    tstring getTmpLogoFramePath(int vindex, int logoIndex = -1) const;

    tstring getTmpChapterExePath(int vindex) const;

    tstring getTmpChapterExeOutPath(int vindex) const;

    tstring getTmpChapterExeErrPath(int vindex) const;

    tstring getTmpTrimAVSPath(int vindex) const;

    tstring getTmpJlsPath(int vindex) const;

    tstring getTmpDivPath(int vindex) const;

    tstring getTmpChapterPath(EncodeFileKey key) const;


    tstring getTmpNicoJKASSPath(NicoJKType type) const;

    tstring getTmpNicoJKASSPath(EncodeFileKey key, NicoJKType type) const;

    tstring getVfrTmpFile1Path(EncodeFileKey key, ENUM_FORMAT format) const;

    tstring getVfrTmpFile2Path(EncodeFileKey key, ENUM_FORMAT format) const;

    tstring getM2tsMetaFilePath(EncodeFileKey key) const;

    const tchar* getOutputExtention(ENUM_FORMAT format) const;

    tstring getOutFileBaseWithoutPrefix() const;

    tstring getOutFileBase(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const;

    tstring getOutFilePath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const;

    tstring getOutASSPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx, NicoJKType jktype) const;

    tstring getOutWebVTTPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const;
    
    tstring getOutSrtGenPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const;

    tstring getOutWebVTTGenPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec, int langidx) const;

    tstring getOutPSCFilePath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const;

    tstring getOutChapterPath(EncodeFileKey key, EncodeFileKey keyMax, ENUM_FORMAT format, VIDEO_STREAM_FORMAT codec) const;

    tstring getCMOnlyChapterPath(EncodeFileKey key, EncodeFileKey keyMax) const;

    tstring getOutSummaryPath() const;

    tstring getDRCSMapPath() const;

    tstring getDRCSOutPath(const std::string& md5) const;

    bool isDumpFilter() const;

    tstring getFilterGraphDumpPath(EncodeFileKey key) const;

    bool isZoneAvailable() const;

    bool isZoneWithoutBitrateAvailable() const;

    bool isZoneWithQualityAvailable() const;

    // ゾーンを時刻(秒)で指定するか
    bool isZoneTimeBased() const;

    bool isEncoderSupportVFR() const;

    // 目標ビットレートにVFR補正(vfrBitrateScale)を掛ける必要があるか
    bool isVFRBitrateScaleNeeded() const;

    bool isBitrateCMEnabled() const;

    tstring getOptions(
        int numFrames,
        VIDEO_STREAM_FORMAT srcFormat, double srcBitrate, bool pulldown,
        int pass, const std::vector<BitrateZone>& zones, const tstring& optionFilePath, double vfrBitrateScale,
        EncodeFileKey key, const EncoderOptionInfo& eoInfo, bool chunkIsCM = false) const;

    void dump() const;

    void CreateTempDir();

private:
    Config conf;
    bool vceVaapi = false;
    TempDirectory tmpDir;
    std::vector<CMType> cmtypes;
    std::vector<NicoJKType> nicojktypes;

    const tchar* decoderToString(DECODER_TYPE decoder) const;

    const tchar* formatToString(ENUM_FORMAT fmt) const;

    tstring regtmp(tstring str) const;
};

