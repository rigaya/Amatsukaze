/**
* Amtasukaze Avisynth Source Plugin
* Copyright (c) 2017-2019 Nekopanda
*
* This software is released under the MIT License.
* http://opensource.org/licenses/mit-license.php
*/

#include "AmatsukazeTestImpl.h"
#include "CMAnalyze.h"
#include "FileUtils.h"
#include "faad.h"
#include <thread>
#include <chrono>
#include <filesystem>
#include <cstring>
#include <stdexcept>

/* static */ int test::PrintCRCTable(AMTContext& ctx, const ConfigWrapper& setting) {
    CRC32 crc;

    const uint32_t* table = crc.getTable();

    for (int i = 0; i < 256; i++) {
        fprintf(stderr, "0x%08x%c", table[i], ((i + 1) % 8) ? ',' : '\n');
    }

    return 0;
}

/* static */ int test::CheckCRC(AMTContext& ctx, const ConfigWrapper& setting) {
    CRC32 crc;

    auto toBytesBE = [](uint8_t* bytes, uint32_t data) {
        bytes[3] = ((data >> 0) & 0xFF);
        bytes[2] = ((data >> 8) & 0xFF);
        bytes[1] = ((data >> 16) & 0xFF);
        bytes[0] = ((data >> 24) & 0xFF);
        };

    const uint8_t* data = (const uint8_t*)"ABCD";
    uint32_t result = crc.calc(data, 4, 123456);
    // fprintf(stderr, "RESULT: 0x%x\n");
    uint8_t buf[4]; toBytesBE(buf, result);
    uint32_t t = crc.calc(data, 4, 123456);
    result = crc.calc(buf, 4, t);

    if (result != 0) {
        fprintf(stderr, "[CheckCRC] Result does not match: 0x%x\n", result);
        return 1;
    }

    return 0;
}

/* static */ int test::ReadBits(AMTContext& ctx, const ConfigWrapper& setting) {
    uint8_t data[16];
    srand(0);
    for (int i = 0; i < (int)sizeof(data); i++) data[i] = rand();

    //uint16_t a = read16(data);
    //uint32_t b = read24(data);
    //uint32_t c = read32(data);
    //uint64_t d = read40(data);
    uint64_t e = read48(data);

    fprintf(stderr, "sum=%f\n", double(e));

    return 0;
}

/* static */ int test::CheckAutoBuffer(AMTContext& ctx, const ConfigWrapper& setting) {
    srand(0);

    std::unique_ptr<uint8_t[]> buf = std::unique_ptr<uint8_t[]>(new uint8_t[65536]);
    int addCnt = 0;
    int delCnt = 0;

    AutoBuffer ab;
    for (int i = 0; i < 10000; i++) {
        int addNum = rand();
        int delNum = rand();

        for (int c = 0; c < addNum; c++) {
            buf[c] = addCnt++;
        }
        //fprintf(stderr, "Add %d\n", addNum);
        ab.add(MemoryChunk(buf.get(), addNum));

        uint8_t *data = ab.ptr();
        for (int c = 0; c < (int)ab.size(); c++) {
            if (data[c] != ((delCnt + c) & 0xFF)) {
                fprintf(stderr, "[CheckAutoBuffer] Result does not match\n");
                return 1;
            }
        }

        delNum = std::min<int>(delNum, (int)ab.size());
        //fprintf(stderr, "Del %d\n", delNum);
        ab.trimHead(delNum);
        delCnt += delNum;
    }

    return 0;
}

/* static */ int test::CaptionTextLength(AMTContext& ctx, const ConfigWrapper& setting) {
    struct TestCase {
        LPCWSTR text;
        int expected;
    };
    constexpr WCHAR HIGH_SURROGATE_TEST_VALUE = static_cast<WCHAR>(0xD800);
    constexpr WCHAR LOW_SURROGATE_TEST_VALUE = static_cast<WCHAR>(0xDC00);
    const WCHAR unpairedHighSurrogate[] = { HIGH_SURROGATE_TEST_VALUE, 0 };
    const WCHAR unpairedLowSurrogate[] = { LOW_SURROGATE_TEST_VALUE, 0 };
    const TestCase testCases[] = {
        { L"", 0 },
        { L"AB", 2 },
        { L"\U00020000", 1 },
        { L"\u9022\uFE00", 1 },
        { L"\u9022\uFE0F", 1 },
        { L"\u9022\uFE10", 2 },
        { L"\u1820\u180B", 1 },
        { L"\u1820\u180D", 1 },
        { L"\u1820\u180F", 1 },
        { L"\u9022\U000E0101", 1 },
        { L"\u9022\U000E0100", 1 },
        { L"\u9022\U000E01EF", 1 },
        { L"\u9022\U000E00FF", 2 },
        { L"\u9022\U000E01F0", 2 },
        { L"A\u9022\U000E0101B", 3 },
        { L"\U000E0101", 1 },
        { L"\u9022\U000E0101\U000E0102", 2 },
        { unpairedHighSurrogate, 1 },
        { unpairedLowSurrogate, 1 },
    };

    for (const auto& testCase : testCases) {
        const int actual = CountCaptionTextCharacters(testCase.text);
        if (actual != testCase.expected) {
            ctx.errorF(_T("字幕表示文字数が一致しません: 期待値=%d, 実際=%d"), testCase.expected, actual);
            return 1;
        }
    }

    struct CharacterTestCase {
        LPCWSTR text;
        bool expectedZeroSpacing;
    };
    const CharacterTestCase characterTestCases[] = {
        { L"A", false },
        { L"\u9022", false },
        { L"\U00020BB7", true },
        { L"\U0001F600", true },
        { L"\u9022\uFE00", true },
        { L"\u9022\U000E0101", true },
        { L"\u1820\u180B", true },
        { L"\U000E0101", true },
    };
    for (const auto& testCase : characterTestCases) {
        const CaptionTextCharacter character = GetCaptionTextCharacter(testCase.text);
        const size_t expectedLength = std::wstring(testCase.text).size();
        if (character.length != expectedLength
            || character.requiresASSZeroSpacing != testCase.expectedZeroSpacing) {
            ctx.errorF(_T("字幕表示文字の解析結果が一致しません: WCHAR数=%zu/%zu, ASS字間0=%d/%d"),
                character.length, expectedLength,
                character.requiresASSZeroSpacing, testCase.expectedZeroSpacing);
            return 1;
        }
    }

    CaptionLine captionLine = {};
    captionLine.text = L"A\u9022\U000E0101B\U00020BB7C\u9022\uFE00D\U0001F600E";
    captionLine.planeW = 960;
    captionLine.planeH = 540;
    captionLine.posX = 100;
    captionLine.posY = 100;

    CaptionFormat format = {};
    format.pos = 0;
    format.charW = 36;
    format.charH = 36;
    format.width = 40.0f * CountCaptionTextCharacters(captionLine.text.c_str());
    format.height = 40;
    format.textColor = { 0xFF, 0xFF, 0xFF, 0xFF };
    format.backColor = { 0, 0, 0, 0x80 };
    format.sizeMode = CP_STR_NORMAL;
    captionLine.formats.push_back(format);

    const std::vector<OutCaptionLine> lines = { { 0, 90000, &captionLine } };
    CaptionASSFormatter formatter(ctx);
    const std::wstring ass = formatter.generate(lines);
    const std::wstring expectedASS =
        L"{\\pos(102,98)}A"
        L"{\\fsp0}\u9022\U000E0101"
        L"{\\fsp4}B"
        L"{\\fsp0}\U00020BB7"
        L"{\\fsp4}C"
        L"{\\fsp0}\u9022\uFE00"
        L"{\\fsp4}D"
        L"{\\fsp0}\U0001F600"
        L"{\\fsp4}E";
    if (ass.find(expectedASS) == std::wstring::npos) {
        ctx.error(_T("ASSの字間回避出力が一致しません"));
        return 1;
    }
    return 0;
}

/* static */ int test::VerifyMpeg2Ps(AMTContext& ctx, const ConfigWrapper& setting) {
    enum {
        BUF_SIZE = 1400 * 1024 * 1024, // 1GB
    };
    auto buf = std::unique_ptr<uint8_t[]>(new uint8_t[BUF_SIZE]);
    FILE* fp = fsopenT(setting.getSrcFilePath().c_str(), _T("rb"), _SH_DENYNO);
    if (fp == nullptr) {
        return 1;
    }
    try {
        AMTContext ctx;
        PsStreamVerifier psVerifier(ctx);

        size_t readBytes = fread(buf.get(), 1, BUF_SIZE, fp);
        psVerifier.verify(MemoryChunk(buf.get(), readBytes));
    } catch (const Exception& e) {
        _ftprintf(stderr, _T("Verify MPEG2-PS Error: 例外がスローされました -> %s\n"), e.message());
        return 1;
    }
    fclose(fp);
    fp = NULL;

    return 0;
}

/* static */ int test::ReadTS(AMTContext& ctx, const ConfigWrapper& setting) {
    try {
        auto splitter = std::unique_ptr<AMTSplitter>(new AMTSplitter(ctx, setting));
        if (setting.getServiceId() > 0) {
            splitter->setServiceId(setting.getServiceId());
        }
        StreamReformInfo reformInfo = splitter->split();
        reformInfo.serialize(setting.getStreamInfoPath());
    } catch (const Exception& e) {
        _ftprintf(stderr, _T("ReadTS Error: 例外がスローされました -> %s\n"), e.message());
        return 1;
    }

    return 0;
}

/* static */ int test::AacDecode(AMTContext& ctx, const ConfigWrapper& setting) {
    tstring srcfile = setting.getSrcFilePath() + _T(".aac");
    tstring testfile = setting.getSrcFilePath() + _T(".wav");

    FILE* fp = fsopenT(srcfile.c_str(), _T("rb"), _SH_DENYNO);
    if (fp == nullptr) {
        return 1;
    }

    enum {
        BUF_SIZE = 1024 * 1024, // 1MB
    };
    auto buf = std::unique_ptr<uint8_t[]>(new uint8_t[BUF_SIZE]);
    size_t readBytes = fread(buf.get(), 1, BUF_SIZE, fp);

    AutoBuffer decoded;

    NeAACDecHandle hAacDec = NeAACDecOpen();
    /*
    NeAACDecConfigurationPtr conf = NeAACDecGetCurrentConfiguration(hAacDec);
    conf->outputFormat = FAAD_FMT_16BIT;
    NeAACDecSetConfiguration(hAacDec, conf);
    */

    unsigned long samplerate;
    unsigned char channels;
    if (NeAACDecInit(hAacDec, buf.get(), (unsigned long)readBytes, &samplerate, &channels)) {
        fprintf(stderr, "NeAACDecInit failed\n");
        return 1;
    }

    for (int i = 0; i < (int)readBytes; ) {
        NeAACDecFrameInfo frameInfo;
        void* samples = NeAACDecDecode(hAacDec, &frameInfo, buf.get() + i, (unsigned long)readBytes - i);
        decoded.add(MemoryChunk((uint8_t*)samples, frameInfo.samples * 2));
        i += frameInfo.bytesconsumed;
    }

    // 正解データと比較
    FILE* testfp = fsopenT(testfile.c_str(), _T("rb"), _SH_DENYNO);
    if (testfp == nullptr) {
        return 1;
    }

    auto testbuf = std::unique_ptr<uint8_t[]>(new uint8_t[BUF_SIZE]);
    size_t testBytes = fread(testbuf.get(), 1, BUF_SIZE, testfp);
    // data chunkを探す
    for (int i = sizeof(RiffHeader); ; ) {
        if (!(i < (int)testBytes - 8)) {
            _ftprintf(stderr, _T("出力が小さすぎます\n"));
            return 1;
        }
        if (read32(testbuf.get() + i) == 'data') {
            int testLength = (int)testBytes - i - 8;
            const uint16_t* pTest = (const uint16_t*)(testbuf.get() + i + 8);
            const uint16_t* pDec = (const uint16_t*)decoded.ptr();
            if (testLength != (int)decoded.size()) {
                _ftprintf(stderr, _T("結果のサイズが合いません\n"));
                return 1;
            }
            // AACのデコード結果は小数なので丸め誤差を考慮して
            for (int c = 0; c < testLength / 2; c++) {
                if ((std::abs((int)pTest[c] - (int)pDec[c]) > 1)) {
                    _ftprintf(stderr, _T("デコード結果が合いません\n"));
                    return 1;
                }
            }
            break;
        }
        i += *(uint32_t*)(testbuf.get() + i + 4) + 8;
    }

    NeAACDecClose(hAacDec);
    fclose(fp);
    fclose(testfp);

    return 0;
}

/* static */ int test::WaveWriteHeader(AMTContext& ctx, const ConfigWrapper& setting) {
    tstring dstfile = setting.getOutFilePath(EncodeFileKey(), EncodeFileKey(), setting.getFormat(), VS_H264);

    FILE* fp = fsopenT(dstfile.c_str(), _T("wb"), _SH_DENYNO);
    if (fp == nullptr) {
        fprintf(stderr, "failed to open file...\n");
        return 1;
    }

    int writeSeconds = 300;
    int sampleRate = 24000;
    int bitsPerSample = 8;
    int nChannels = 1;

    uint8_t* samples = (uint8_t*)malloc(writeSeconds * sampleRate * nChannels * (bitsPerSample / 2));
    for (int i = 0; i < writeSeconds * sampleRate; i++) {
        for (int c = 0; c < nChannels; c++) {
            samples[i * nChannels + c] = (i % sampleRate);
        }
    }

    writeWaveHeader(fp, nChannels, sampleRate, bitsPerSample, writeSeconds * sampleRate);
    if (fwrite(samples, writeSeconds * sampleRate * nChannels, 1, fp) != 1) {
        fprintf(stderr, "failed to write file...\n");
        return 1;
    }

    free(samples);
    fclose(fp);

    return 0;
}

/* static */ int test::ProcessTest(AMTContext& ctx, const ConfigWrapper& setting) {
    class ProcTest : public EventBaseSubProcess {
    public:
        ProcTest() : EventBaseSubProcess(_T("x264.exe --help")) {}
    protected:
        virtual void onOut(bool isErr, MemoryChunk mc) {
            fwrite(mc.data, mc.length, 1, stdout);
        }
    };

    ProcTest proc;
    proc.start();
    proc.join();

    return 0;
}

extern "C" AMATSUKAZE_API int TestSubProcessStartOrder(const tchar* childCommand) {
    StdRedirectedSubProcess process(childCommand, 2, false, false, true);
    // 子は標準入力の合図が届くまで何も書かない。
    // joinableの観測なので、スレッドが実際に実行された時刻に依存しない。
    if (process.isRunning()) {
        process.join();
        return 1;
    }
    process.start();
    uint8_t go = 'G';
    process.write(MemoryChunk(&go, sizeof(go)));
    if (process.join() != 23 || process.join() != 23 || process.isRunning()) return 2;

    bool outSeen = false;
    bool errSeen = false;
    for (const auto& line : process.getCapturedLines()) {
        const std::string text(line.begin(), line.end());
        outSeen |= text == "child stdout";
        errSeen |= text == "child stderr";
    }
    if (!outSeen || !errSeen || process.getCapturedLines().size() != 2) return 3;

    // フィルタのstdoutを回収スレッドで消費せず、下流のstdinへ渡す。
    StdRedirectedSubProcess producer(tstring(childCommand) + _T(" --forward"), 2, false, false, true, {}, true);
    StdRedirectedSubProcess consumer(childCommand, 2, false, false, true);
    producer.start();
    auto forwarded = producer.detachStdOutReadHandle();
    if (!forwarded) return 4;
    try {
        consumer.start(&forwarded);
        producer.write(MemoryChunk(&go, sizeof(go)));
    } catch (...) {
        closePipeHandle(forwarded);
        producer.join();
        throw;
    }
    const int producerExit = producer.join();
    const int consumerExit = consumer.join();
    return !forwarded && producerExit == 7 && consumerExit == 23
        && producer.getCapturedLines().size() == 1 && consumer.getCapturedLines().size() == 2 ? 0 : 4;
}

/* static */ int test::FileStreamInfo(AMTContext& ctx, const ConfigWrapper& setting) {
    StreamReformInfo reformInfo = StreamReformInfo::deserialize(ctx, setting.getStreamInfoPath());
    reformInfo.prepare(false, false, false);
    auto audioDiffInfo = reformInfo.genAudio({ CMTYPE_BOTH }, 0);
    audioDiffInfo.printAudioPtsDiff(ctx);
    reformInfo.printOutputMapping([&](EncodeFileKey key) {
        const auto& file = reformInfo.getEncodeFile(key);
        return setting.getOutFilePath(file.outKey, file.keyMax, getActualOutputFormat(key, reformInfo, setting), VS_H264);
        });
    return 0;
}

/* static */ int test::ParseArgs(AMTContext& ctx, const ConfigWrapper& setting) {
    const_cast<ConfigWrapper&>(setting).CreateTempDir();
    setting.dump();
    return 0;
}

/* static */ int test::LogoFrameTest(AMTContext& ctx, const ConfigWrapper& setting) {
    {
        auto env = make_unique_ptr(CreateScriptEnvironment2());
        PClip clip = env->Invoke("Import", tchar_to_string(setting.getFilterScriptPath()).c_str()).AsClip();

        logo::LogoFrame logof(ctx, setting.getLogoPath(), 0.1f);
        logof.scanFrames(clip, {}, 0, 1, env.get());
        logof.writeResult(setting.getTmpLogoFramePath(0));

        ctx.infoF(_T("BestLogo: %s\n"), setting.getLogoPath()[logof.getBestLogo()].c_str());
        ctx.infoF(_T("LogoRatio: %f\n"), logof.getLogoRatio());
    }

    return 0;
}
test::TestSplitDualMono::TestSplitDualMono(AMTContext& ctx, const std::vector<tstring>& outpaths)
    : DualMonoSplitter(ctx)
    , file0(new File(outpaths[0], _T("wb")))
    , file1(new File(outpaths[1], _T("wb"))) {}

/* virtual */ void test::TestSplitDualMono::OnOutFrame(int index, MemoryChunk mc) {
    ((index == 0) ? file0.get() : file1.get())->write(mc);
}

/* static */ int test::SplitDualMonoAAC(AMTContext& ctx, const ConfigWrapper& setting) {
    std::vector<tstring> outpaths;
    outpaths.push_back(setting.getIntAudioFilePath(EncodeFileKey(), 0, setting.getAudioEncoder()));
    outpaths.push_back(setting.getIntAudioFilePath(EncodeFileKey(), 1, setting.getAudioEncoder()));
    TestSplitDualMono splitter(ctx, outpaths);

    File src(setting.getSrcFilePath(), _T("rb"));
    int sz = (int)src.size();
    std::unique_ptr<uint8_t[]> buf = std::unique_ptr<uint8_t[]>(new uint8_t[sz]);
    src.read(MemoryChunk(buf.get(), sz));

    for (int offset = 0; offset + 7 <= sz; ) {
        AdtsHeader header;
        if (!header.parse(buf.get() + offset, 7)) {
            THROW(FormatException, "Failed to parse AAC frame ...");
        }
        if (offset + header.frame_length > sz) {
            THROW(FormatException, "frame_length too long ...");
        }
        splitter.inputPacket(MemoryChunk(buf.get() + offset, header.frame_length));
        offset += header.frame_length;
    }

    return 0;
}

/* static */ int test::AACDecodeTest(AMTContext& ctx, const ConfigWrapper& setting) {
    File src(setting.getSrcFilePath(), _T("rb"));
    int sz = (int)src.size();
    std::unique_ptr<uint8_t[]> buf = std::unique_ptr<uint8_t[]>(new uint8_t[sz]);
    src.read(MemoryChunk(buf.get(), sz));

    NeAACDecHandle hAacDec = NeAACDecOpen();
    NeAACDecConfigurationPtr conf = NeAACDecGetCurrentConfiguration(hAacDec);
    conf->outputFormat = FAAD_FMT_16BIT;
    NeAACDecSetConfiguration(hAacDec, conf);


    for (int offset = 0; offset + 7 <= sz; ) {
        AdtsHeader header;
        if (!header.parse(buf.get() + offset, 7)) {
            THROW(FormatException, "Failed to parse AAC frame ...");
        }
        if (offset + header.frame_length > sz) {
            THROW(FormatException, "frame_length too long ...");
        }
        if (offset == 0) {
            unsigned long samplerate;
            unsigned char channels;
            if (NeAACDecInit(hAacDec, buf.get() + offset, (int)header.frame_length, &samplerate, &channels)) {
                ctx.warn(_T("NeAACDecInitに失敗"));
                return 1;
            }
        }
        NeAACDecFrameInfo frameInfo;
        void* samples = NeAACDecDecode(hAacDec, &frameInfo, buf.get() + offset, header.frame_length);
        if (frameInfo.error != 0) {
            THROW(FormatException, "デコード失敗 ...");
        }
        offset += header.frame_length;
    }

    return 0;
}

/* static */ int test::CaptionASS(AMTContext& ctx, const ConfigWrapper& setting) {
    try {
        StreamReformInfo reformInfo = StreamReformInfo::deserialize(ctx, setting.getStreamInfoPath());

        reformInfo.prepare(false, false, false);
        auto audioDiffInfo = reformInfo.genAudio({ CMTYPE_BOTH }, 0);
        audioDiffInfo.printAudioPtsDiff(ctx);

        CaptionASSFormatter formatterASS(ctx);
        CaptionSRTFormatter formatterSRT(ctx);
        const auto& keys = reformInfo.getOutFileKeys();
        for (int i = 0; i < (int)keys.size(); i++) {
            auto key = keys[i];
            auto& capList = reformInfo.getEncodeFile(key).captionList;
            for (int lang = 0; lang < (int)capList.size(); lang++) {
                WriteUTF8File(
                    setting.getTmpASSFilePath(key, lang),
                    formatterASS.generate(capList[lang]));
                WriteUTF8File(
                    setting.getTmpSRTFilePath(key, lang),
                    formatterSRT.generate(capList[lang]));
            }
        }
    } catch (const Exception& e) {
        _ftprintf(stderr, _T("CaptionASS Error: 例外がスローされました -> %s\n"), e.message());
        return 1;
    }

    return 0;
}

/* static */ int test::EncoderOptionParse(AMTContext& ctx, const ConfigWrapper& setting) {
    auto info = ParseEncoderOption(ENCODER_NVENC, setting.getEncoderOptions());
    PrintEncoderInfo(ctx, info);
    return 0;
}

/* static */ int test::DecodePerformance(AMTContext& ctx, const ConfigWrapper& setting) {
    using namespace av;

    InputContext inputCtx(setting.getSrcFilePath());
    if (avformat_find_stream_info(inputCtx(), NULL) < 0) {
        THROW(FormatException, "avformat_find_stream_info failed");
    }
    AVStream *videoStream = av::GetVideoStream(inputCtx());
    if (videoStream == NULL) {
        THROW(FormatException, "Could not find video stream ...");
    }
    AVCodecID vcodecId = videoStream->codecpar->codec_id;
    const AVCodec *pCodec = avcodec_find_decoder(vcodecId);
    if (pCodec == NULL) {
        THROW(FormatException, "Could not find decoder ...");
    }
    CodecContext codecCtx(pCodec);
    if (avcodec_parameters_to_context(codecCtx(), videoStream->codecpar) != 0) {
        THROW(FormatException, "avcodec_parameters_to_context failed");
    }
    codecCtx()->thread_count = GetFFmpegThreads(GetProcessorCount() - 2, videoStream->codecpar->height);
    if (avcodec_open2(codecCtx(), pCodec, NULL) != 0) {
        THROW(FormatException, "avcodec_open2 failed");
    }

    Stopwatch sw;
    sw.start();

    int nframes = 0;
    Frame frame;
    AVPacket packet = AVPacket();
    while (av_read_frame(inputCtx(), &packet) == 0) {
        if (packet.stream_index == videoStream->index) {
            if (avcodec_send_packet(codecCtx(), &packet) != 0) {
                THROW(FormatException, "avcodec_send_packet failed");
            }
            while (avcodec_receive_frame(codecCtx(), frame()) == 0) {
                nframes++;
            }
        }
        av_packet_unref(&packet);
    }

    // flush decoder
    if (avcodec_send_packet(codecCtx(), NULL) != 0) {
        THROW(FormatException, "avcodec_send_packet failed");
    }
    while (avcodec_receive_frame(codecCtx(), frame()) == 0) {
        nframes++;
    }

    sw.stop();
    double sec = sw.getTotal();
    printf("%f sec for %d frames ... %f fps\n", sec, nframes, nframes / sec);

    return 0;
}

/* static */ int test::BitrateZones(AMTContext& ctx, const ConfigWrapper& setting) {
    std::vector<double> durations;
    double elapsed = 0;
    double tick = 1000.0 * 1001 / 60000;
    for (int i = 0; i < 30; i++) {
        durations.push_back(elapsed); elapsed += tick * 2;
        durations.push_back(elapsed); elapsed += tick * 3;
    }
    for (int i = 0; i < 40; i++) {
        durations.push_back(elapsed); elapsed += tick * 1;
    }
    for (int i = 0; i < 50; i++) {
        durations.push_back(elapsed); elapsed += tick * 2;
    }
    std::vector<EncoderZone> cmzones;
    cmzones.push_back(EncoderZone{ 40, 80 });
    cmzones.push_back(EncoderZone{ 110, 130 });

    auto ret = MakeVFRBitrateZones(durations, cmzones, 0.6, 60000, 1001, 1.0, 0.15);

    if (ret.size() != 3) THROW(TestException, "");
    if (ret[0].startFrame != 0) THROW(TestException, "");
    if (ret[0].endFrame != 40) THROW(TestException, "");
    if (ret[0].bitrate != 2.5) THROW(TestException, "");
    if (ret[1].startFrame != 40) THROW(TestException, "");
    if (ret[1].endFrame != 128) THROW(TestException, "");
    if (std::abs(1.195 - ret[1].bitrate) > 0.01) THROW(TestException, "");
    if (ret[2].startFrame != 128) THROW(TestException, "");
    if (ret[2].endFrame != 150) THROW(TestException, "");
    if (ret[2].bitrate != 2.0) THROW(TestException, "");

    return 0;
}

/* static */ int test::BitrateZonesBug(AMTContext& ctx, const ConfigWrapper& setting) {
    File dump(setting.getSrcFilePath(), _T("rb"));
    auto timeCodes = dump.readArray<double>();
    auto cmzones = dump.readArray<EncoderZone>();
    auto bitrateCM = dump.readValue<double>();
    auto fpsNum = dump.readValue<int>();
    auto fpsDenom = dump.readValue<int>();
    auto timeFactor = dump.readValue<double>();
    auto costLimit = dump.readValue<double>();

    auto ret = MakeVFRBitrateZones(timeCodes, cmzones, bitrateCM, fpsNum, fpsDenom, timeFactor, costLimit);

    return 0;
}

/* static */ int test::VFRInputDetection(AMTContext& ctx, const ConfigWrapper& setting) {
    auto makeIntervals = [](int normalCount, int alternateCount, double normal, double alternate,
        double normalRepeat = 1.0, double alternateRepeat = 1.0) {
        std::vector<VFRFrameInterval> intervals;
        intervals.reserve(normalCount + alternateCount);
        for (int i = 0; i < normalCount; i++) intervals.push_back({ normal, normalRepeat });
        for (int i = 0; i < alternateCount; i++) intervals.push_back({ alternate, alternateRepeat });
        return intervals;
        };

    if (AnalyzeVFRFrameIntervals(makeIntervals(1000, 0, 3003.0, 0.0)).detected) {
        THROW(TestException, "CFRをVFRと誤判定しました");
    }
    if (AnalyzeVFRFrameIntervals(makeIntervals(500, 500, 3000.0, 3003.0)).detected) {
        THROW(TestException, "微小なPTS差をVFRと誤判定しました");
    }
    if (AnalyzeVFRFrameIntervals(makeIntervals(750, 250, 3003.0, 4504.5, 1.0, 1.5)).detected) {
        THROW(TestException, "RFFをVFRと誤判定しました");
    }
    if (AnalyzeVFRFrameIntervals(makeIntervals(950, 50, 3003.0, 6006.0)).detected) {
        THROW(TestException, "少数のdropをVFRと誤判定しました");
    }
    if (AnalyzeVFRFrameIntervals(makeIntervals(950, 50, 3003.0, 7507.5, 1.0, 1.5)).detected) {
        THROW(TestException, "RFF直後の少数dropをVFRと誤判定しました");
    }
    if (!AnalyzeVFRFrameIntervals(makeIntervals(750, 250, 3003.0, 4500.0)).detected) {
        THROW(TestException, "VFRを検出できませんでした");
    }
    if (!AnalyzeVFRFrameIntervals(makeIntervals(750, 250, 3003.0, 9009.0)).detected) {
        THROW(TestException, "継続的なPTS間隔異常を検出できませんでした");
    }
    if (AnalyzeVFRFrameIntervals(makeIntervals(950, 50, 3003.0, 4500.0)).detected) {
        THROW(TestException, "10%未満の副候補をVFRと判定しました");
    }
    auto mixedIntervals = makeIntervals(600, 200, 1501.5, 3753.75);
    const auto fps120 = makeIntervals(0, 200, 0.0, 750.75);
    mixedIntervals.insert(mixedIntervals.end(), fps120.begin(), fps120.end());
    if (!AnalyzeVFRFrameIntervals(mixedIntervals).detected) {
        THROW(TestException, "24/60/120fps混在をVFRとして検出できませんでした");
    }
    return 0;
}

/* static */ int test::PrintfBug(AMTContext& ctx, const ConfigWrapper& setting) {
    File txtf(setting.getSrcFilePath(), _T("rb"));
    std::vector<char> strv(txtf.size());
    txtf.read(MemoryChunk((uint8_t*)strv.data(), strv.size()));
    printf("txt len: %d\n", (int)strv.size());
    std::string str(strv.begin(), strv.end());
    ctx.info(char_to_tstring(str));
    return 0;
}

/* static */ int test::ResourceTest(AMTContext& ctx, const ConfigWrapper& setting) {
    srand((int)time(0));
    ResourceManger rm(ctx, setting.getInPipe(), setting.getOutPipe());
    for (int i = 0; i < 10000; i++) {
        ctx.infoF(_T("Test Loop: %d"), i);
        rm.wait(HOST_CMD_TSAnalyze);
        std::this_thread::sleep_for(std::chrono::milliseconds(rand() % 300));
        rm.wait(HOST_CMD_CMAnalyze);
        std::this_thread::sleep_for(std::chrono::milliseconds(rand() % 300));
        rm.wait(HOST_CMD_Filter);
        std::this_thread::sleep_for(std::chrono::milliseconds(rand() % 100));
        auto encodeRes = rm.request(HOST_CMD_Encode);
        if (encodeRes.IsFailed()) {
            // リソースが確保できていなかったら確保できるまで待つ
            encodeRes = rm.wait(HOST_CMD_Encode);
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(rand() % 1000));
        rm.wait(HOST_CMD_Mux);
        std::this_thread::sleep_for(std::chrono::milliseconds(rand() % 300));
    }
    return 0;
}

namespace {

constexpr int64_t CAPTION_TEST_WRAP = int64_t(1) << 33;
constexpr int64_t CAPTION_TEST_BASE = CAPTION_TEST_WRAP - 6000;

void CaptionStreamExpect(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

// 30fpsの8フレームを33bitのPTS境界にまたがって作る。
std::unique_ptr<StreamReformInfo> MakeCaptionStreamFixture(AMTContext& ctx, bool withText) {
    std::vector<FileVideoFrameInfo> video(8);
    std::vector<FileAudioFrameInfo> audio(8);
    for (int i = 0; i < 8; i++) {
        auto& frame = video[i];
        frame.PTS = frame.DTS = (CAPTION_TEST_BASE + 3000 * i) & (CAPTION_TEST_WRAP - 1);
        frame.isGopStart = i == 0;
        frame.progressive = true;
        frame.pic = PIC_FRAME;
        frame.type = i == 0 ? FRAME_I : FRAME_P;
        frame.codedDataSize = 100;
        frame.fileOffset = 100 * i;
        frame.format.format = VS_MPEG2;
        frame.format.width = frame.format.displayWidth = 1920;
        frame.format.height = frame.format.displayHeight = 1080;
        frame.format.sarWidth = frame.format.sarHeight = 1;
        frame.format.frameRateNum = 30;
        frame.format.frameRateDenom = 1;
        frame.format.progressive = frame.format.fixedFrameRate = true;
        audio[i].PTS = frame.PTS;
        audio[i].numSamples = 1600;
        audio[i].format.channels = AUDIO_STEREO;
        audio[i].format.sampleRate = 48000;
        audio[i].codedDataSize = 100;
        audio[i].fileOffset = 100 * i;
    }
    std::vector<CaptionItem> captions;
    if (withText) {
        CaptionItem visible = {};
        visible.PTS = CAPTION_TEST_BASE + 3000;
        visible.line = std::make_unique<CaptionLine>();
        visible.line->text = L"日";
        captions.push_back(std::move(visible));
        CaptionItem clear = {};
        clear.PTS = (CAPTION_TEST_BASE + 15000) & (CAPTION_TEST_WRAP - 1);
        captions.push_back(std::move(clear));
    }
    std::vector<CaptionPesItem> pes = {
        { CAPTION_TEST_BASE, { 0x80, 0xff, 0x00, 0x01 } },
        { (CAPTION_TEST_BASE + 9000) & (CAPTION_TEST_WRAP - 1), { 0x80, 0xff, 0x01 } },
        { (CAPTION_TEST_BASE + 12000) & (CAPTION_TEST_WRAP - 1), {} },
    };
    std::vector<StreamEvent> events = {
        { PID_TABLE_CHANGED, 0, 0, 1 },
        { VIDEO_FORMAT_CHANGED, 0, 0, 0 },
        { AUDIO_FORMAT_CHANGED, 0, 0, 0 },
    };
    std::vector<TimeInfo> times;
    return std::make_unique<StreamReformInfo>(ctx, 1, video, audio, captions, events, times, std::move(pes));
}

class CaptionStreamTempFile {
public:
    std::filesystem::path path;
    CaptionStreamTempFile() : path(std::filesystem::temp_directory_path() /
        ("amatsukaze-caption-test-" + std::to_string(
            std::chrono::steady_clock::now().time_since_epoch().count()) + ".bin")) {}
    ~CaptionStreamTempFile() {
        std::error_code error;
        std::filesystem::remove(path, error);
    }
};

void CheckCaptionSerialization(AMTContext& ctx) {
    auto original = MakeCaptionStreamFixture(ctx, false);
    CaptionStreamTempFile temporary;
    original->serialize(temporary.path.native());
    auto restored = StreamReformInfo::deserialize(ctx, temporary.path.native());
    const auto& expected = original->getCaptionPesList();
    const auto& actual = restored.getCaptionPesList();
    CaptionStreamExpect(actual.size() == expected.size(), "生PESの個数が保存後に変化した");
    for (size_t i = 0; i < actual.size(); i++) {
        CaptionStreamExpect(actual[i].PTS == expected[i].PTS && actual[i].data == expected[i].data,
            "生PESのPTSまたはペイロードが保存後に変化した");
    }
    // 旧形式は先頭がnumVideoFileで、バージョンヘッダーを持たない。
    {
        File legacy(temporary.path.native(), _T("wb"));
        legacy.writeValue(1);
    }
    bool rejected = false;
    try {
        auto ignored = StreamReformInfo::deserialize(ctx, temporary.path.native());
    } catch (const FormatException&) {
        rejected = true;
    }
    CaptionStreamExpect(rejected, "旧ストリーム情報が拒否されなかった");
}

void CheckCaptionWrap(AMTContext& ctx) {
    // 管理PESだけでCaption.dllの字幕文がなくても、prepareで補正される。
    auto reform = MakeCaptionStreamFixture(ctx, false);
    reform->prepare(false, false, false);
    const auto& pts = reform->getModifiedCaptionPesPTS();
    CaptionStreamExpect(pts.size() == 3 && pts[0] == CAPTION_TEST_BASE &&
        pts[1] == CAPTION_TEST_BASE + 9000 && pts[2] == CAPTION_TEST_BASE + 12000,
        "生PESの33bitラップ補正または管理PESのみの入力処理が不正");
    reform->clearCaptionItems();
    CaptionStreamExpect(reform->getCaptionPesList().empty() && reform->getModifiedCaptionPesPTS().empty(),
        "字幕無効化後に生PESが残った");
}

void CheckCaptionMapping(AMTContext& ctx) {
    auto reform = MakeCaptionStreamFixture(ctx, true);
    reform->prepare(false, false, false);
    reform->applyCMZones(0, { { 2, 4 } }, {});
    reform->genAudio({ CMTYPE_NONCM }, 0);
    const auto& keys = reform->getOutFileKeys();
    CaptionStreamExpect(keys.size() == 1, "字幕写像fixtureの出力ファイル数が不正");
    const auto key = keys.front();
    struct Interval {
        int startOffset, endOffset;
        bool visible;
        double expectedStart, expectedEnd;
    };
    const Interval intervals[] = {
        { 3000, 15000, true, 1.0 / 30.0, 3.0 / 30.0 },
        { 6000, 12000, false, 0.0, 0.0 },
        { 12000, 15000, true, 2.0 / 30.0, 3.0 / 30.0 },
        { 6001, 12001, true, 2.0 / 30.0, 3.0 / 30.0 },
        { -3000, 3000, true, 0.0, 1.0 / 30.0 },
        { 21000, 27000, true, 5.0 / 30.0, 6.0 / 30.0 },
        { 24000, 27000, false, 0.0, 0.0 },
        { 15000, 15000, false, 0.0, 0.0 },
    };
    for (const auto& interval : intervals) {
        double start = -1.0, end = -1.0;
        const bool visible = reform->mapCaptionInterval(key,
            CAPTION_TEST_BASE + interval.startOffset, CAPTION_TEST_BASE + interval.endOffset, start, end);
        CaptionStreamExpect(visible == interval.visible, "CM境界の字幕表示判定が不正");
        if (visible) {
            CaptionStreamExpect(std::abs(start - interval.expectedStart) < 1e-12 &&
                std::abs(end - interval.expectedEnd) < 1e-12, "CM境界の字幕開始または終了時刻が不正");
        }
    }
    const auto& ass = reform->getEncodeFile(key).captionList;
    CaptionStreamExpect(ass.size() == 1 && ass[0].size() == 1 &&
        ass[0][0].start == 3000.0 &&
        ass[0][0].end == 9000.0,
        "ASSの開始・終了境界が従来期待値と一致しない");
    CaptionStreamExpect(reform->getLastCaptionSourcePTS(key) == CAPTION_TEST_BASE + 24000,
        "PGS終端用の最終ソースPTSが不正");
}

}

extern "C" AMATSUKAZE_API int CheckCaptionStreamForTest(
    int testCase, char* diagnostic, size_t diagnosticSize) noexcept {
    const auto writeDiagnostic = [&](const char* message) {
        if (diagnostic && diagnosticSize) {
            const size_t count = (std::min)(std::strlen(message), diagnosticSize - 1);
            std::memcpy(diagnostic, message, count);
            diagnostic[count] = '\0';
        }
    };
    try {
        AMTContext ctx;
        switch (testCase) {
        case 0: CheckCaptionSerialization(ctx); break;
        case 1: CheckCaptionWrap(ctx); break;
        case 2: CheckCaptionMapping(ctx); break;
        default: throw std::invalid_argument("未対応の字幕ストリームテスト番号");
        }
        writeDiagnostic("");
        return 1;
    } catch (const std::exception& error) {
        writeDiagnostic(error.what());
    } catch (...) {
        writeDiagnostic("字幕ストリームテストで不明な例外が発生した");
    }
    return 0;
}

namespace {
class CollectingPsHandler : public PsStreamWriter::EventHandler {
public:
    std::vector<uint8_t> data;
    void onStreamData(MemoryChunk mc) override { data.insert(data.end(), mc.data, mc.data + mc.length); }
};

std::vector<uint8_t> MakePesForTest(uint8_t streamId, int64_t pts, int64_t dts, const uint8_t* payload, size_t length) {
    const bool hasDts = dts >= 0;
    const int headerData = hasDts ? 10 : 5;
    std::vector<uint8_t> pes = { 0, 0, 1, streamId, 0, 0, 0x80, (uint8_t)(hasDts ? 0xC0 : 0x80), (uint8_t)headerData };
    auto timestamp = [&](uint8_t prefix, int64_t t) {
        pes.push_back((uint8_t)((prefix << 4) | (((t >> 30) & 7) << 1) | 1));
        pes.push_back((uint8_t)((t >> 22) & 0xFF));
        pes.push_back((uint8_t)((((t >> 15) & 0x7F) << 1) | 1));
        pes.push_back((uint8_t)((t >> 7) & 0xFF));
        pes.push_back((uint8_t)(((t & 0x7F) << 1) | 1));
    };
    timestamp(hasDts ? 3 : 2, pts);
    if (hasDts) timestamp(1, dts);
    pes.insert(pes.end(), payload, payload + length);
    const size_t packetLength = pes.size() - 6;
    if (packetLength <= 0xFFFF) {
        pes[4] = (uint8_t)(packetLength >> 8);
        pes[5] = (uint8_t)packetLength;
    } // 映像の大きなPESはPES_packet_length=0 (長さ不定)
    return pes;
}
}

extern "C" int WritePsStreamForTest(const PsWriterInputForTest* inputs, size_t inputCount,
    uint8_t* output, size_t outputCapacity, size_t* outputLength) {
    if ((inputCount > 0 && inputs == nullptr) || outputLength == nullptr) return -1;
    *outputLength = 0;
    try {
        AMTContext ctx;
        PsStreamWriter writer(ctx);
        CollectingPsHandler handler;
        writer.setHandler(&handler);
        writer.outHeader(0x02, 0x0F); // MPEG-2 video / AAC (ADTS)
        int64_t clock = 0;
        for (size_t i = 0; i < inputCount; i++) {
            const auto& input = inputs[i];
            auto pes = MakePesForTest(input.isVideo ? 0xE0 : 0xC0, input.PTS, input.DTS, input.payload, input.payloadLength);
            PESPacket packet(MemoryChunk(pes.data(), pes.size()));
            if (!packet.parse()) return -1;
            if (input.isVideo) {
                std::vector<VideoFrameInfo> frames(1);
                frames[0] = VideoFrameInfo();
                frames[0].PTS = input.PTS;
                frames[0].DTS = input.DTS >= 0 ? input.DTS : input.PTS;
                writer.outVideoPesPacket(clock, frames, packet);
            } else {
                std::vector<AudioFrameData> frames(1);
                frames[0] = AudioFrameData();
                frames[0].PTS = input.PTS;
                frames[0].format = { AUDIO_STEREO, 48000 };
                writer.outAudioPesPacket(0, clock, frames, packet);
            }
        }
        const uint8_t endCode[] = { 0, 0, 1, 0xB9 };
        handler.data.insert(handler.data.end(), endCode, endCode + sizeof(endCode));
        int verified = 0;
        try {
            PsStreamVerifier verifier(ctx);
            verifier.verify(MemoryChunk(handler.data.data(), handler.data.size()));
        } catch (const Exception&) {
            verified = 1;
        }
        *outputLength = handler.data.size();
        if (output == nullptr || outputCapacity < handler.data.size()) return -2;
        std::copy(handler.data.begin(), handler.data.end(), output);
        return verified;
    } catch (...) {
        return -1;
    }
}

extern "C" AMATSUKAZE_API int ApplyCMCutOffsetForTest(int frameCount,
    const EncoderZone* zones, size_t zoneCount, const int* divisions, size_t divisionCount,
    int cmType, int offsetFrames, int* frameDivisions, size_t outputCapacity) {
    if (frameCount <= 0 || !frameDivisions || outputCapacity < (size_t)frameCount ||
        (zoneCount && !zones) || (divisionCount && !divisions) ||
        cmType < CMTYPE_BOTH || cmType > CMTYPE_EDGE_TRIM) return -1;
    try {
        AMTContext ctx;
        std::vector<FileVideoFrameInfo> video(frameCount);
        std::vector<FileAudioFrameInfo> audio(frameCount);
        for (int i = 0; i < frameCount; i++) {
            auto& frame = video[i];
            frame.PTS = frame.DTS = 90000 + 3000 * i;
            frame.isGopStart = i == 0;
            frame.progressive = true;
            frame.pic = PIC_FRAME;
            frame.type = i == 0 ? FRAME_I : FRAME_P;
            frame.codedDataSize = 100;
            frame.fileOffset = 100 * i;
            frame.format.format = VS_MPEG2;
            frame.format.width = frame.format.displayWidth = 1920;
            frame.format.height = frame.format.displayHeight = 1080;
            frame.format.sarWidth = frame.format.sarHeight = 1;
            frame.format.frameRateNum = 30;
            frame.format.frameRateDenom = 1;
            frame.format.progressive = frame.format.fixedFrameRate = true;
            audio[i].PTS = frame.PTS;
            audio[i].numSamples = 1600;
            audio[i].format.channels = AUDIO_STEREO;
            audio[i].format.sampleRate = 48000;
            audio[i].codedDataSize = 100;
            audio[i].fileOffset = 100 * i;
        }
        std::vector<CaptionItem> captions;
        std::vector<StreamEvent> events = {
            { PID_TABLE_CHANGED, 0, 0, 1 },
            { VIDEO_FORMAT_CHANGED, 0, 0, 0 },
            { AUDIO_FORMAT_CHANGED, 0, 0, 0 },
        };
        std::vector<TimeInfo> times;
        StreamReformInfo reform(ctx, 1, video, audio, captions, events, times);
        reform.prepare(false, false, false);
        std::vector<EncoderZone> cmzones;
        if (zoneCount) cmzones.assign(zones, zones + zoneCount);
        std::vector<int> divs;
        if (divisionCount) divs.assign(divisions, divisions + divisionCount);
        reform.applyCMZones(0, cmzones, divs);
        reform.genAudio({ (CMType)cmType }, offsetFrames);
        std::fill(frameDivisions, frameDivisions + frameCount, -1);
        for (const auto& key : reform.getOutFileKeys()) {
            const auto& file = reform.getEncodeFile(key);
            for (const auto index : file.videoFrames) {
                if (index < 0 || index >= frameCount || frameDivisions[index] != -1) return -1;
                frameDivisions[index] = key.div;
            }
        }
        return 0;
    } catch (...) {
        return -1;
    }
}

namespace {
int evaluateLegacyLogoOffInJL(const tstring& commandPath) {
    try {
        File file(commandPath, _T("r"));
        std::string str;
        while (file.getline(str)) {
            auto pos = str.find('#');
            if (pos != std::string::npos) {
                str.erase(pos);
            }
            if (str.find("LogoOff") != std::string::npos) {
                return LOGO_OFF_IN_JL_TEST_MATCH;
            }
        }
        return LOGO_OFF_IN_JL_TEST_NO_MATCH;
    } catch (const IOException&) {
        return LOGO_OFF_IN_JL_TEST_IO_ERROR;
    } catch (...) {
        return LOGO_OFF_IN_JL_TEST_UNEXPECTED_ERROR;
    }
}

int evaluateCurrentLogoOffInJL(const ConfigWrapper& setting) {
    try {
        return CMAnalyze::hasLogoOffInJL(setting)
            ? LOGO_OFF_IN_JL_TEST_MATCH
            : LOGO_OFF_IN_JL_TEST_NO_MATCH;
    } catch (const IOException&) {
        return LOGO_OFF_IN_JL_TEST_IO_ERROR;
    } catch (...) {
        return LOGO_OFF_IN_JL_TEST_UNEXPECTED_ERROR;
    }
}
}

extern "C" AMATSUKAZE_API int CompareLogoOffInJLForTest(
    const tchar* commandPath, int* legacyOutcome, int* currentOutcome) {
    if (commandPath == nullptr || legacyOutcome == nullptr || currentOutcome == nullptr) {
        return LOGO_OFF_IN_JL_TEST_INVALID_ARGUMENT;
    }
    try {
        AMTContext ctx;
        Config config{};
        config.encoderFilter = ENCODER_INVALID;
        config.audioFormatChangeMode = AFC_SPLIT;
        config.joinLogoScpCmdPath = commandPath;
        ConfigWrapper setting(ctx, config);

        *legacyOutcome = evaluateLegacyLogoOffInJL(commandPath);
        *currentOutcome = evaluateCurrentLogoOffInJL(setting);
        return LOGO_OFF_IN_JL_TEST_SUCCESS;
    } catch (...) {
        return LOGO_OFF_IN_JL_TEST_SETUP_ERROR;
    }
}

extern "C" AMATSUKAZE_API int CheckLogoFramePreparationForTest(
    const tchar* logoPath, int* eagerMaxYSize,
    int* deferredMaxYSizeBefore, int* deferredMaxYSizeAfter) {
    if (logoPath == nullptr || eagerMaxYSize == nullptr ||
        deferredMaxYSizeBefore == nullptr || deferredMaxYSizeAfter == nullptr) {
        return -1;
    }
    try {
        AMTContext ctx;
        const std::vector<tstring> logoFiles = { logoPath };
        logo::LogoFrame eager(ctx, logoFiles, 0.35f, true, false);
        logo::LogoFrame deferred(ctx, logoFiles, 0.35f, true, true);
        *eagerMaxYSize = eager.getMaxYSize();
        *deferredMaxYSizeBefore = deferred.getMaxYSize();
        deferred.prepareLogoData();
        *deferredMaxYSizeAfter = deferred.getMaxYSize();
        return 0;
    } catch (...) {
        return -2;
    }
}
